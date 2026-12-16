"""Consumes the package the way an application does, from a NuGet feed, outside this repository.

Packs src/Tryanks.Fuju.Web into a feed in a temporary directory, under a version no cache has seen, and publishes a
small application there that selects it as its README says (Fuju.Sdk, FujuPlatformPackage for the browser). The check
fails when the pack, the restore or the Release publish fails or warns, when the published site lacks its page or the
package's assembly, or when the trimmed site still carries Fuju's scene rendering (its atlases, tessellation and
damage tracking) or any WebGPU code or WGSL shader. With --browser it also opens the site and waits for its first frame.

With --desktop it also builds, from the same feed, a desktop application that references the package with a plain
PackageReference and serves its interface to browsers (RemoteBrowserServer): the build must put the page, its scripts
and fonts in fuju-web/ beside it, and the application, run, must serve a page whose first frame shows its text (opened
in --browser, Chromium by default). It opens a window on the desktop while it runs.

With --server it also builds, from the same feed, an application that serves browsers with no desktop
(RemoteBrowserServer.Run) as the README's project file and program have it: plain Microsoft.NET.Sdk, the package and
Fuju.Native for the runtime. Run, it must open no window, serve a page whose first frame shows its text, and, sent
SIGTERM, tell the page the application has ended and exit with 0.

  python3 tools/verify/check_package.py [--source FEED]... [--browser chromium] [--desktop] [--server]

--source adds a feed for the Fuju packages, for a Fuju version global.json pins that is not on nuget.org. Exits
non-zero on the first failure; the temporary directory is removed unless --keep is given.

The restore and the publish extract packages into a packages directory inside the temporary directory, reading those
already in the user's NuGet cache from there without copying them, so the check version of the package never reaches
the user's cache; the check fails if it does.
"""

import argparse
import glob
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from xml.sax.saxutils import escape

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
PACKAGE = "Tryanks.Fuju.Web"

# Types of Fuju's Scene rendering that a site whose windows paint into a sink must not carry, and markers of WebGPU
# and WGSL code. GlyphAtlas is not among them: its name stays, a type with no fields, because PaintContext's text stroke
# names it on a path a sink never takes. Its code cannot stay without AtlasAllocator, which is checked.
SCENE_TYPES = ("ImageAtlas", "ColorGlyphAtlas", "AtlasAllocator", "DamageTracker", "TrackingRenderer",
               "PathTriangulator", "PathStroker", "BoundsTree")
GPU_MARKERS = (b"wgpu", b"WGSL", b"@vertex", b"@fragment", b"navigator.gpu")

APP = """using Fuju;

[Main]
public sealed class CheckApp : App
{
    protected override Window MainWindow() => Window("Package check", new Size(480, 320), () => UI.Text("Hello from a feed"));
}
"""


DESKTOP_APP = """using Fuju;
using Tryanks.Fuju.Web.Remote;

[Main]
public sealed class DesktopCheckApp : App
{
    protected override Window MainWindow() => Window("Package check", new Size(480, 320), () => UI.Text("Hello from a feed"));

    protected override void OnStarted() => System.Console.WriteLine("CHECK_URL " + RemoteBrowserServer.Start(this).Url);
}
"""

SERVER_PROGRAM = """using Fuju;
using Tryanks.Fuju.Web.Remote;

return RemoteBrowserServer.Run(new ServerCheckApp(), new RemoteBrowserOptions
{
    SettingsPath = "",
    Started = server => System.Console.WriteLine("CHECK_URL " + server.Url),
});

internal sealed class ServerCheckApp : App
{
    protected override Window MainWindow() => Window("Package check", new Size(480, 320), () => UI.Text("Hello from a feed"));
}
"""

FUJU_WEB_FILES = ("remote.html", "fuju_domweb.core.js", "fuju_remote.js", "fuju-fonts.json", "fuju-fonts/default.ttf")


def check_desktop(work, version, browser):
    """A desktop application that references the package plainly and serves its interface to browsers."""
    app = os.path.join(work, "desktop")
    os.makedirs(app)
    shutil.copy(os.path.join(work, "nuget.config"), os.path.join(app, "nuget.config"))
    with open(os.path.join(app, "global.json"), "w") as f:
        json.dump({"msbuild-sdks": {"Fuju.Sdk": fuju_version()}}, f)
    with open(os.path.join(app, "DesktopCheckApp.csproj"), "w") as f:
        f.write(f"""<Project Sdk="Fuju.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>WinExe</OutputType>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="{PACKAGE}" Version="{version}" />
  </ItemGroup>
</Project>
""")
    with open(os.path.join(app, "DesktopCheckApp.cs"), "w") as f:
        f.write(DESKTOP_APP)
    out = os.path.join(work, "desktop-out")
    run(["dotnet", "build", "-c", "Release", "-o", out], app, os.path.join(work, "desktop.log"))
    missing = [name for name in FUJU_WEB_FILES if not os.path.exists(os.path.join(out, "fuju-web", name))]
    if missing:
        fail(f"the desktop build lacks fuju-web/{missing}")

    exe = os.path.join(out, "DesktopCheckApp" + (".exe" if os.name == "nt" else ""))
    process = subprocess.Popen([exe], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    try:
        url = None
        deadline = time.time() + 60
        while url is None and time.time() < deadline:
            line = process.stdout.readline()
            if not line:
                break
            if line.startswith("CHECK_URL "):
                url = line.split(" ", 1)[1].strip()
        if url is None:
            fail(f"the desktop application printed no address (exit {process.poll()})")
        sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
        from harness import open_app

        with open_app(url, browser) as page:
            page.page.wait_for_function(
                "() => Array.from(document.querySelectorAll('span.fuju-text')).some(s => s.textContent.includes('Hello'))",
                timeout=10000)
            page.assert_clean()
    finally:
        process.kill()
        process.wait()
    return url


def check_server(work, version, browser):
    """An application that serves browsers with no desktop, as the README writes it."""
    app = os.path.join(work, "server")
    os.makedirs(app)
    shutil.copy(os.path.join(work, "nuget.config"), os.path.join(app, "nuget.config"))
    with open(os.path.join(app, "ServerCheckApp.csproj"), "w") as f:
        f.write(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <PublishAot>true</PublishAot>
    <InvariantGlobalization>true</InvariantGlobalization>
    <FujuNativeRid>$(RuntimeIdentifier)</FujuNativeRid>
    <FujuNativeRid Condition="'$(FujuNativeRid)' == ''">$(NETCoreSdkRuntimeIdentifier)</FujuNativeRid>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="{PACKAGE}" Version="{version}" />
    <PackageReference Include="Fuju.Native.$(FujuNativeRid)" Version="{fuju_version()}" />
  </ItemGroup>
</Project>
""")
    with open(os.path.join(app, "Program.cs"), "w") as f:
        f.write(SERVER_PROGRAM)
    out = os.path.join(work, "server-out")
    run(["dotnet", "build", "-c", "Release", "-o", out], app, os.path.join(work, "server.log"))
    missing = [name for name in FUJU_WEB_FILES if not os.path.exists(os.path.join(out, "fuju-web", name))]
    if missing:
        fail(f"the server build lacks fuju-web/{missing}")

    exe = os.path.join(out, "ServerCheckApp" + (".exe" if os.name == "nt" else ""))
    process = subprocess.Popen([exe], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    try:
        url = None
        deadline = time.time() + 60
        while url is None and time.time() < deadline:
            line = process.stdout.readline()
            if not line:
                break
            if line.startswith("CHECK_URL "):
                url = line.split(" ", 1)[1].strip()
        if url is None:
            fail(f"the server printed no address (exit {process.poll()})")
        sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
        from harness import open_app

        with open_app(url, browser) as page:
            page.page.wait_for_function(
                "() => Array.from(document.querySelectorAll('span.fuju-text')).some(s => s.textContent.includes('Hello'))",
                timeout=10000)
            page.assert_clean()
            if os.name != "nt":
                import signal
                process.send_signal(signal.SIGTERM)
                code = process.wait(15)
                page.page.wait_for_function(
                    "() => (document.querySelector('.fuju-exited')?.textContent || '').includes('The application has ended')",
                    timeout=10000)
                if code != 0:
                    fail(f"the server exited with {code} on SIGTERM")
    finally:
        if process.poll() is None:
            process.kill()
        process.wait()
    return url


def fail(message):
    print(f"PACKAGE_CHECK_FAIL {message}")
    sys.exit(1)


def run(args, cwd, log):
    print("+ " + " ".join(args))
    with open(log, "w") as out:
        code = subprocess.run(args, cwd=cwd, stdout=out, stderr=subprocess.STDOUT).returncode
    text = open(log).read()
    warnings = sorted(set(line.strip() for line in text.splitlines() if re.search(r"\bwarning [A-Z]+[0-9]+", line)))
    if code != 0 or warnings:
        print(text[-6000:])
        fail(f"{' '.join(args[:2])} exited {code} with {len(warnings)} warning(s)")


def user_packages_folder():
    """The NuGet cache the user's builds use (NUGET_PACKAGES, else what dotnet reports)."""
    if os.environ.get("NUGET_PACKAGES"):
        return os.path.abspath(os.environ["NUGET_PACKAGES"])
    out = subprocess.run(["dotnet", "nuget", "locals", "global-packages", "--list"], capture_output=True, text=True).stdout
    match = re.search(r"global-packages:\s*(.+)", out)
    if not match:
        fail(f"cannot find the NuGet cache: {out!r}")
    return os.path.abspath(match.group(1).strip())


def fuju_version():
    with open(os.path.join(ROOT, "global.json")) as f:
        return json.load(f)["msbuild-sdks"]["Fuju.Sdk"]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--source", action="append", default=[], help="an extra feed for the Fuju packages")
    parser.add_argument("--browser", choices=("chromium", "firefox", "webkit"))
    parser.add_argument("--desktop", action="store_true", help="also check a desktop application serving its interface")
    parser.add_argument("--server", action="store_true", help="also check an application serving browsers with no desktop")
    parser.add_argument("--keep", action="store_true", help="keep the temporary directory")
    args = parser.parse_args()

    # The real path: a path through a symbolic link (/var on macOS) makes MSBuild build referenced projects twice.
    work = os.path.realpath(tempfile.mkdtemp(prefix="fuju-web-package-"))
    try:
        feed = os.path.join(work, "feed")
        app = os.path.join(work, "app")
        os.makedirs(feed)
        os.makedirs(app)
        version = "0.0.0-check." + time.strftime("%Y%m%d%H%M%S", time.gmtime())

        sources = [("check", feed)] + [(f"extra{i}", s) for i, s in enumerate(args.source)]
        sources.append(("nuget.org", "https://api.nuget.org/v3/index.json"))
        user_cache = user_packages_folder()
        # On a machine that has restored nothing yet the folder is not there, and NuGet fails on a fallback folder
        # that does not exist.
        os.makedirs(user_cache, exist_ok=True)
        packages = os.path.join(work, "packages")
        config = os.path.join(work, "nuget.config")
        with open(config, "w") as f:
            f.write('<?xml version="1.0" encoding="utf-8"?>\n<configuration>\n')
            f.write(f'  <config>\n    <add key="globalPackagesFolder" value="{escape(packages)}" />\n  </config>\n')
            f.write(f'  <fallbackPackageFolders>\n    <clear />\n    <add key="user" value="{escape(user_cache)}" />\n  </fallbackPackageFolders>\n')
            f.write('  <packageSources>\n    <clear />\n')
            for key, value in sources:
                f.write(f'    <add key="{key}" value="{escape(value)}" />\n')
            f.write("  </packageSources>\n")
            # A configuration above the temporary directory may map packages to sources this one does not have.
            f.write("  <packageSourceMapping>\n    <clear />\n  </packageSourceMapping>\n</configuration>\n")
        # NUGET_PACKAGES would override the configuration's packages directory.
        os.environ.pop("NUGET_PACKAGES", None)
        shutil.copy(config, os.path.join(app, "nuget.config"))

        run(["dotnet", "pack", os.path.join(ROOT, "src", PACKAGE, PACKAGE + ".csproj"), "-c", "Release",
             f"-p:Version={version}", "-o", feed, "--configfile", config], ROOT, os.path.join(work, "pack.log"))
        if not os.path.exists(os.path.join(feed, f"{PACKAGE}.{version}.nupkg")):
            fail(f"the pack wrote no {PACKAGE}.{version}.nupkg")

        with open(os.path.join(app, "global.json"), "w") as f:
            json.dump({"msbuild-sdks": {"Fuju.Sdk": fuju_version()}}, f)
        with open(os.path.join(app, "CheckApp.csproj"), "w") as f:
            f.write(f"""<Project>
  <PropertyGroup>
    <RuntimeIdentifier Condition="'$(RuntimeIdentifier)' == ''">browser-wasm</RuntimeIdentifier>
  </PropertyGroup>

  <Import Project="Sdk.props" Sdk="Fuju.Sdk" />

  <PropertyGroup>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>

  <PropertyGroup>
    <FujuPlatformPackage>{PACKAGE}</FujuPlatformPackage>
    <FujuPlatformPackageVersion>{version}</FujuPlatformPackageVersion>
    <FujuPlatformPackagePlatform>browser</FujuPlatformPackagePlatform>
  </PropertyGroup>

  <Import Project="Sdk.targets" Sdk="Fuju.Sdk" />
</Project>
""")
        with open(os.path.join(app, "CheckApp.cs"), "w") as f:
            f.write(APP)

        out = os.path.join(work, "publish")
        run(["dotnet", "publish", "-c", "Release", "-o", out], app, os.path.join(work, "publish.log"))

        site = os.path.join(out, "wwwroot")
        if not os.path.exists(os.path.join(site, "index.html")):
            fail("the published site has no index.html")
        framework = os.path.join(site, "_framework")
        ours = glob.glob(os.path.join(framework, PACKAGE + ".*wasm")) + glob.glob(os.path.join(framework, PACKAGE + ".dll"))
        fuju = [p for p in glob.glob(os.path.join(framework, "Fuju.*")) if re.fullmatch(r"Fuju(\.[a-z0-9]+)?\.(wasm|dll)", os.path.basename(p))]
        if not ours or not fuju:
            fail(f"the site lacks {PACKAGE}'s or Fuju's assembly: {sorted(os.listdir(framework))}")

        # The audit reads names from the assemblies' metadata; a name the site must keep shows it can.
        core = open(fuju[0], "rb").read()
        if b"LayoutPass" not in core or b"DomPaintSink" not in open(ours[0], "rb").read():
            fail("the audit cannot read type names from the site's assemblies")
        kept = [t for t in SCENE_TYPES if re.search(rb"(?<![A-Za-z])" + t.encode() + rb"(?![A-Za-z])", core)]
        if kept:
            fail(f"the trimmed {os.path.basename(fuju[0])} still has scene types: {kept}")
        for directory, _, files in os.walk(site):
            for name in files:
                data = open(os.path.join(directory, name), "rb").read()
                found = [m.decode() for m in GPU_MARKERS if m in data]
                if found or name.endswith(".wgsl"):
                    fail(f"{os.path.relpath(os.path.join(directory, name), site)} has GPU code: {found or name}")

        if args.browser:
            sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
            from harness import open_app

            with open_app(site, args.browser) as page:
                page.page.wait_for_function(
                    "() => Array.from(document.querySelectorAll('span.fuju-text')).some(s => s.textContent.includes('Hello'))",
                    timeout=10000)
                page.assert_clean()

        if args.desktop:
            check_desktop(work, version, args.browser or "chromium")
        if args.server:
            check_server(work, version, args.browser or "chromium")

        leaked = glob.glob(os.path.join(user_cache, PACKAGE.lower(), "0.0.0-check.*"))
        if leaked:
            fail(f"check versions reached the user's NuGet cache: {leaked}")

        print(f"PACKAGE_CHECK_PASS version={version} assemblies={os.path.basename(fuju[0])},{os.path.basename(ours[0])} "
              f"scene-types=0 gpu-code=0" + (f" browser={args.browser}" if args.browser else "")
              + (" desktop=served" if args.desktop else "") + (" server=served,sigterm" if args.server else ""))
    finally:
        if args.keep:
            print("kept " + work)
        else:
            shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    main()
