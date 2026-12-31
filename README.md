# Tryanks.Fuju.Web

A third-party implementation of Fuju's browser platform that draws with the DOM; it is not the official `Fuju.Web`
package, which draws with WebGPU or WebGL. It presents windows with DOM elements, CSS, SVG and 2D `<canvas>` bitmaps
through `IPaintSink`, and hosts plain text inputs as real `<input>` and `<textarea>` elements through
`IPlatformNativeTextFields`. Fuju draws fields with inline tokens, including each token's controls.

## Usage in an application

The package links native code into the WebAssembly runtime, which needs the .NET WebAssembly workload:
`dotnet workload install wasm-tools`. Start from Fuju's browser template, whose project file already has the shape
below and whose `global.json` gives the version of `Fuju.Sdk` (`msbuild-sdks`); this version of the package depends on
Fuju `0.1.0-preview.40`:

```sh
dotnet new install Fuju.Templates
dotnet new fuju-web -n MyApp
```

Then add the project's `PropertyGroup` below that names `Tryanks.Fuju.Web` to `MyApp/MyApp/MyApp.csproj`, before its
`Sdk.targets` import, and publish in `MyApp/MyApp`.

Because `<RuntimeIdentifier>browser-wasm</RuntimeIdentifier>` selects the WebAssembly SDK during MSBuild evaluation,
import `Fuju.Sdk` explicitly around it, and select `Tryanks.Fuju.Web` with `FujuPlatformPackage`, confined to the
browser by `FujuPlatformPackagePlatform`, so that the application's other targets keep Fuju's own platforms:

```xml
<Project>
  <PropertyGroup>
    <RuntimeIdentifier Condition="'$(RuntimeIdentifier)' == ''">browser-wasm</RuntimeIdentifier>
  </PropertyGroup>

  <Import Project="Sdk.props" Sdk="Fuju.Sdk" />

  <PropertyGroup>
    <FujuPlatformPackage>Tryanks.Fuju.Web</FujuPlatformPackage>
    <FujuPlatformPackageVersion>0.1.0-preview.40</FujuPlatformPackageVersion>
    <FujuPlatformPackagePlatform>browser</FujuPlatformPackagePlatform>
  </PropertyGroup>

  <Import Project="Sdk.targets" Sdk="Fuju.Sdk" />
</Project>
```

Keep `[Main]` on your `App` subclass as usual; `Fuju.Sdk` reads `PlatformEntryAttribute` from the platform package and
generates the browser entry point. `dotnet publish -c Release` writes the site to `bin/Release/net11.0/publish/wwwroot`
(`artifacts/publish/<project>/release/wwwroot` with `UseArtifactsOutput`).

A component's JavaScript library (`FujuWebScriptLibrary`, see Fuju's guide to system resources) is linked into the
site, whether it comes from a package, a referenced project or the application itself.

The application's settings are stored in the page's `localStorage` under its id: `FujuApplicationId`, else
`FujuBundleIdentifier`, else the assembly name.

In WebAssembly and on a served page, Fuju follows the browser's ordered language preferences
(`navigator.languages`) and the regional format and hour cycle reported by `Intl.DateTimeFormat`.
A served page sends these preferences when it connects. A browser language change updates that page's
windows without changing the desktop or other connections. Application and subtree overrides work
the same way as on the desktop.

## Serving a desktop application to browsers

A desktop application (macOS, Windows or Linux, Native AOT included) can also serve its interface to browsers: every
page that opens the address it prints gets the application's main window again, painted with the DOM as in
WebAssembly and sharing the application's state, while the desktop window runs as usual. No WebAssembly is involved:
the page downloads about 185 KB of HTML and script and the fonts its text is laid out in (the Showcase's page: 565 KB
uncompressed, of which 380 KB fonts, against 18 MB for its WebAssembly site, 14.1 MB of it `dotnet.native.wasm`).

Reference the package as a plain `PackageReference` (not through `FujuPlatformPackage`, which would make it the
application's platform) and start the server from `OnStarted`, in one call:

```xml
<PackageReference Include="Tryanks.Fuju.Web" Version="0.1.0-preview.40" />
```

```csharp
protected override void OnStarted()
{
    var server = RemoteBrowserServer.Start(this);
    Console.WriteLine(server.Url); // http://127.0.0.1:<port>/?t=<token>
}
```

The server measures the text the page's fonts lack with the application's platform's own text system
(`App.TextSystem`: Core Text on macOS, DirectWrite on Windows, the Linux platform's on Linux) and decodes the pages'
images with its decoder (`App.ImageDecoder`), as the application's own windows do; nothing is given for either.
`RemoteBrowserOptions` says where to listen (below).

The package's build files copy the page, its two scripts and the fonts (`default.ttf` unless `FujuWebDefaultFont` is
`false`, and the `FujuWebFont` items) to `fuju-web/` beside the executable, in the build output and the publish
directory alike; its WebAssembly build targets stay inert. `samples/ShowcaseDesktop` runs the Showcase this way
(`dotnet run --project samples/ShowcaseDesktop`).

### What a served page is

- **Windows.** Each connection is a platform of its own (`IPlatform`), on which the application opens its main window
  (`App.OpenMainWindow(IPlatform)`) on the application's UI thread; its window paints through the same `DomPaintSink`
  as in WebAssembly, and the frames go to the page over a WebSocket, where the same `fuju_domweb.core.js` applies them.
  The page's pointer, wheel, keys and focus come back the same way. Each page has its own window, size and pixel
  ratio; what the application keeps outside its components (a `Signal<T>` in a static field, a model object) is shared
  by every window, desktop and browser, and what a component keeps (`[State]`) belongs to its window. A secondary
  window opens in the same page, over the main one.
- **Frames.** The page's animation frame is the clock: the window asks for a frame, the page answers at its next
  animation frame after applying what it has received, and only then is the frame painted, so frames never queue.
- **Popups and accessibility.** Menus, context menus, tooltips, flyouts and the lists and pickers of controls open as
  surfaces of their own over the window, as in WebAssembly (a submenu over its menu, a secondary window's over that
  window); the application places them, the page having reported where each window is in its viewport, and a click
  elsewhere in the page dismisses them. The window's accessibility tree, its popups' content in it, goes to the page
  when it changes and is mirrored as the "Accessibility" section says, with the same focus and actions.
- **Text the bundled fonts lack** (Chinese, Japanese, Korean, emoji) is measured by the application's platform's text
  system, and the browser draws it in its own fonts at that width. Where the browser's fallback font differs from the desktop's (in
  the Showcase on macOS, up to 8% for kana), the glyphs are spaced to fit; the layout is the desktop's.

### Text fields and keys

Plain `TextField`, `PasswordBox`, `TextArea` and number boxes, in the window or in a popup, are the page's own `<input>` and
`<textarea>` elements, as in WebAssembly, each owned by its place in the accessibility mirror: the browser's caret,
selection, clipboard (copy, cut and paste are the browser's, once each), password reveal and input method, a
composition reported as it starts and ends, so that composed text reaches the bound value as one edit and one undo
step. Focus moves between them and the rest of the window, and the page's loss of focus reaches Fuju before the
field's.

The field's text and selection live in the page, which never waits for the application: keys in a field act at once
(only Tab, which moves Fuju's focus, is kept from the browser), and each edit then goes to the application, where it
is an event of the window as a key is: what the application left pending (a value it gave the field since its last
frame) runs first, and Fuju reads the edit in the text that gave the field, at the place it maps it to (before the
part that changed, after it, or at its offset inside it), and the field is given the result, with the caret after the
edit. Text the application sets reaches the page after the user may have typed more: each edit typed since is made
again on it, mapped the same way, and the result is reported back, so an echo of older text changes nothing, a field
emptied after Enter keeps the letters typed after it, a binding that rewrites the input rewrites them in turn, and
letters typed inside a part the application replaced stay together inside the new one. Text set during a composition
ends it: a change composed before the application set the text is given up, as Fuju gives it up, and what was composed
after it stays as typed text. A selection or focus the application sets is not applied when the user has changed it
since without the application having read it.

Keys typed after Tab are held until the application has moved the focus (a round trip, at most a second), then go
where it is, a Tab among them holding those after it again. In a field the page applies characters, Backspace, Delete
and a multiline field's Enter itself; the other keys of that interval (the caret keys, select-all, paste, undo) reach
the application but do nothing in the field, and an input method's composition started in it is not held. A click
in a field holds nothing: the browser focuses the field at once.

Fuju draws a `TextField` or `TextArea` that edits an `InlineDocument`. Each mention or other token counts as one
position and its buttons remain interactive. The accessibility mirror and clipboard use the token's alternative
text. Pasting that text inserts ordinary characters. An editor Fuju draws takes its text through
a hidden input, with the input method's composition and its range, once the application has focused it. Keys typed
after a click in the window, as after Tab, are held until the application has acted on the click, then go to the
editor it focused.

Keys go to the application without waiting for it, so a page never learns whether one was handled; the page itself
keeps the browser from acting on Tab, Enter, Backspace, Delete, the arrow and paging keys and the primary modifier with
Z or Y.

### What the person at the browser asks for

It happens in their browser, never on the computer the application runs on. The browser allows the clipboard, a
picker and a new tab for a while after the user's click or key (five seconds in Chromium, Firefox and WebKit); the
application's request arrives a round trip after it, so asking while handling the click or key, from a button or a
menu's item alike, succeeds, and asking later is refused, as the request's result says.

- *Clipboard.* A window's clipboard (`AppWindow.Clipboard`) is the browser's, text and HTML, as in WebAssembly; a
  write the browser refuses returns `false`. A paste the user starts (Ctrl+V, Command+V, Shift+Insert) is answered from
  the browser's own paste event, without a prompt. `GetFormatAsync("text/html")` reads formatted text. A rich editor
  can fall back to `GetTextAsync()` in the same paste. Reads and format checks at other times use the browser's
  Clipboard API in a secure context and may prompt for permission.
- *Paste handlers.* `.OnPaste(...)` hears of every paste the user makes, in both hosting modes: with the key, from the
  browser's own menu, and in a native field, whose own paste the page then holds back until the application leaves the
  text to it. What the paste carried answers each read the handler makes in the next five seconds or until the next key
  or click: the image or the files first, say, then the text.
- *Images.* `GetImageAsync` gives the image of a paste the user starts as a PNG, converted by the browser where it is
  another format; at other times it reads the clipboard's through the browser's Clipboard API. `SetImageAsync` copies a
  PNG in a secure context, and returns `false` over plain HTTP.
- *Pasted files.* `GetFilesAsync` gives the files of a paste the user starts, in both hosting modes; an image copied as
  an image is one, which the browser names `image.png`. Call it in the handler of the paste key, or after another read
  made there: the page keeps the files for five seconds, or until the next key or click, and at other times the result
  is null. The files are read-only. A served page sends their names when asked and their bytes as they are read. No
  browser lets a page copy files, so `SetFilesAsync` returns `false`.
- *Full screen.* `UI.FullScreenArea` and `AppWindow.State` use the browser's full screen for the main window, in both
  hosting modes. Where the browser refuses it, the area fills the page.
- *Gestures.* Windows and popups receive a Safari trackpad's pinch and rotation. The scale and angle are relative
  to the start of the gesture. Touchscreen pinches come from the touch pointers on every browser.
- *File drops.* A window or popup with a drop target accepts files from the browser in both hosting modes.
  Accept `DataFormat.Files` with `DragEffects.Copy` and call `GetFilesAsync` in the drop handler. The browser
  gives read-only files. A served page transfers their names when requested and their bytes as they are read.
- *Files.* `FilePicker` opens the browser's pickers, as Fuju's WebAssembly platform does (Fuju's
  `docs/guide/desktop-integration.md`): the File System Access API's in Chromium (open, save, folders), elsewhere an
  `<input type="file">` to open, and saving offers the content as a download. The files' bytes go over the connection
  in chunks of 60 KB the reader asks for, a few ahead, and are written in chunks the page acknowledges, so neither side
  holds more than a few chunks; reads seek. The page lets go of a file once the application no longer refers to its item.
  The items work for as long as the page stays connected, and fail with an `IOException` once it is gone; none can be remembered for a later run (`Remember` returns null).
- *Links.* `UriLauncher.Open` opens a new tab of the browser, without an opener or a referrer; when the browser refuses
  (its popup blocker, a link opened long after the click) the result is `false`.
- *Notifications* are not shown: the WebAssembly platform shows none either, and the application's computer shows none
  on a page's behalf (`SystemNotification.IsSupported` is `false` in a page's window).
- *Settings* are the application's (`AppSettings`): a setting changed from a page is stored where the application
  stores its settings and shows in every window, desktop and browser; the page stores nothing.

### Loopback or another computer

The server listens on the loopback address, on a free port unless told otherwise, and every request must carry the
token made when it starts (`?t=` in `Url`). On the loopback address it answers only to the names `127.0.0.1`, `[::1]`
and `localhost` (against DNS rebinding), and the WebSocket must come from the server's own page (its `Origin`).
`RemoteBrowserOptions.Address` listens elsewhere (`IPAddress.Any` for other computers, which open `Url` with this
computer's network address in place of `127.0.0.1`): then the token is the only lock and there is no TLS, and a page
over plain HTTP from another computer is not a secure context, which the browser's services feel:

| | Loopback (`127.0.0.1`, a secure context) | Another computer over plain HTTP |
|---|---|---|
| Copy text | the Clipboard API, or `execCommand('copy')` where refused | `execCommand('copy')` |
| Copy an image | the Clipboard API | refused (`false`) |
| Paste the user starts, text, images and files | the paste event | the paste event |
| Read at another time | `navigator.clipboard.readText` or `read` (may prompt) | none (`null`) |
| File pickers | Chromium's File System Access pickers; `<input>` and download elsewhere | `<input>` and download in every browser |
| Links | a new tab | a new tab |

### Per browser

| | Chromium | Firefox | WebKit (Safari) |
|---|---|---|---|
| Open, save | File System Access pickers (secure context); files opened can be written again | `<input type="file">`; saving is a download | `<input type="file">`; saving is a download |
| Pick a folder | yes (secure context) | no (`CanPickFolder` is `false`) | no (`CanPickFolder` is `false`) |
| Copy over plain HTTP | `execCommand('copy')` | `execCommand('copy')` | refused (`false`) |
| Read at another time | asks for the clipboard permission | shows its own Paste prompt | shows its own Paste prompt |

### Lifetime and errors

- When the application ends (Cmd+Q, `App.Quit`, its last window closed where that ends it), every page is told so
  before its window closes (`App.Ending`), a page still connecting included, and the application waits up to a second
  for the pages to have been told; `Environment.Exit` tells them as well. A page whose window the application's code
  closes says so instead. `Dispose` tells each page the application stopped serving it and closes its window.
- When the system ends a desktop application, the pages are told in the same way wherever Fuju hears of it:
  - On macOS and Linux, SIGTERM, SIGINT (Ctrl+C) and SIGHUP end the application in order; a second signal ends the
    process at once. So does the end of the user's session: on macOS a log-out, restart or shutdown, on Linux where
    the desktop portal announces it (GNOME, KDE Plasma).
  - On Windows, a log-off, restart or shutdown does. Windows has no such signals: Ctrl+C in the application's console,
    or ending the process from the Task Manager, tells no page.
  - A process that is killed (SIGKILL, Force Quit, `TerminateProcess`) tells no page. Each page then finds its
    connection gone and tries the address again.
- A page that leaves, a broken connection or a malformed message closes that page's window and nothing else; the
  package's own errors never reach the application's run loop. A page reloaded opens a new window, painted in full. A
  version mismatch between page and application ends the connection with a message.
- A page that answers no ping for 20 seconds (its computer slept, its network went away) loses its window, as does a
  page that falls 64 MB behind what the application sends, or sends 16 MB more than the application has taken.
- A page whose connection drops without a word keeps trying the same address and loads afresh, with a new window,
  once the application answers it again; an application started again has a new token, so the page then says to open
  the address it printed.
- `RemoteBrowserServer.ConnectionCount` is tracked: a binding that reads it (`Text(() => $"{server.ConnectionCount}
  browsers")`) follows pages as they come and go.

### Size

The Showcase's desktop sample, published with Native AOT for `osx-arm64`, is 8.81 MB with the server and 6.99 MB
without it (`-p:ServeBrowsers=false`). The server is a socket, a minimal HTTP reader and .NET's own WebSocket
(`WebSocket.CreateFromStream`); `HttpListener` or Kestrel would each add more than the whole mode does, Kestrel with an
ASP.NET Core framework reference.

## Serving an application with no desktop

An application can also run where there is no display at all (a container, a headless server) and exist only in
browsers: it opens no window of its own, and every browser that opens its address gets its main window in a page.
The program is one call:

```csharp
return RemoteBrowserServer.Run(new MyApp(), new RemoteBrowserOptions { Address = IPAddress.Any, Port = 8080 });
```

`MyApp` is an ordinary `App` (`MainWindow()` and the rest), without `[Main]`. The project is a plain console
application that references the package and Fuju's native library for the runtime it is built for (HarfRust lays out
the pages' text), with no Fuju platform package, `Fuju.Sdk` or desktop library:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <PublishAot>true</PublishAot>
    <InvariantGlobalization>true</InvariantGlobalization>
    <FujuNativeRid>$(RuntimeIdentifier)</FujuNativeRid>
    <FujuNativeRid Condition="'$(FujuNativeRid)' == ''">$(NETCoreSdkRuntimeIdentifier)</FujuNativeRid>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Tryanks.Fuju.Web" Version="0.1.0-preview.40" />
    <PackageReference Include="Fuju.Native.$(FujuNativeRid)" Version="0.1.0-preview.40" />
  </ItemGroup>
</Project>
```

`dotnet publish -c Release -r linux-x64` writes one Native AOT executable and `fuju-web/` beside it (the page, its
scripts and fonts, as for a desktop application); copy both. `samples/ShowcaseServer` is the Showcase served this way,
a project of this shape that reads its address, port and settings file from the environment.
`InvariantGlobalization` matters: a minimal Linux image has no ICU.

### One application, many windows

**Every page is another window of one application, in one process.** This is the desktop application's model with
the pages for windows, not a web server's with a session per user:

- What the application keeps outside its components (a `Signal<T>` in a static field, a model object, a cache, a
  database connection) is shared by every page: a change one user makes shows in every other user's page at its next
  frame. What a component keeps (`[State]`) belongs to its window, so to one page. The Showcase shows both: its
  Controls tab's count is a static signal, which two browsers click up together, and each page has its own tab.
- Application-wide settings are application-wide: `AppSettings` is one file for all pages, so a setting one user saves
  is every user's, as is `AppTheme.Mode` (a static).
- All pages share one UI thread. Layout, painting and every event handler of every page run on it one after the other,
  so a handler that blocks it (synchronous I/O, a long computation) stalls every page; do slow work with `await`.
- An exception that escapes the application's code on the UI thread ends the application for every page (each is told
  the application has ended) and is thrown from `Run`, as it ends a desktop application; override
  `App.OnUnhandledException` to log what escapes asynchronous work and carry on. A page's own failures (it leaves, its
  connection breaks, it sends a malformed message, it falls 64 MB behind) close its window and nothing else.
- There is **no isolation between users**: the package does not know who is at a page (see "Who may connect"), keeps
  nothing per user and separates nothing. An application that serves several people and must keep their data apart has
  to do so itself, per window, and must not keep per-user data in shared state. For separate users with separate
  state, run one process per user (or per tenant) behind a proxy that routes to it.

### Lifetime

- The application starts with no window and runs with none for as long as it is not told to stop: pages come and go,
  and the last one closing ends nothing. `App.HasOpenWindows` stays `false` (a page's window is not the application's
  own).
- It ends when its code calls `App.Quit` (its exit code is what `Run` returns) or when the process receives SIGTERM
  (`docker stop`, systemd) or SIGINT (Ctrl+C): every page is told "The application has ended.", the pages still
  connecting included, and `Run` returns 0. A second signal while it ends ends the process at once.
- `App.OnStarted` runs once, when the application starts, outside every window (`AppWindow.Current` throws there), and
  before the server listens, so no page connects before it has run. `RemoteBrowserOptions.Started` runs after it, on
  the UI thread, with the server listening (without it, `Run` prints `Serving at <address>`).
  `RemoteBrowserServer.Start` is for a desktop application's window and throws there: the server is listening already.
- State outside every window works with no page open: an `Effect` started in `OnStarted` runs again when what it read
  changes, whether or not a page is connected.
- If the address and port cannot be listened on, `Run` throws the `SocketException` after `OnStarted` has run, and the
  application has ended (`App.Ending` was raised).

### What the server's platform is

The application runs on a platform of the package's own (no `Fuju.Testing`): a UI thread whose loop sleeps until
something is posted to it (a page's message, a continuation, a signal) and paints nothing itself, since each page's
window is paced by its page's animation frames. With no page and with an idle page open it takes no measurable
processor time (below).

- **Windows.** It has none of its own (`IPlatform.HasWindows` is false), so the core starts the application without
  a main window and never asks it for one; each page's window is on the page's own platform, as with a desktop
  application, and a secondary window opens in the page that asked for it.
- **Clipboard, files, links, notifications.** A page's window has its browser's, as the section on desktop
  applications says. Code outside every window (in `Started`, in application-level work) has none: there is no
  clipboard of the server's own (`Clipboard` is null), `FilePicker` and `UriLauncher` refuse, and
  `SystemNotification.IsSupported` is `false`.
- **Settings** (`AppSettings`) are kept in a JSON file, written whole through a temporary file each time one changes:
  `RemoteBrowserOptions.SettingsPath` names the file or a directory; by default `<application data>/<id>/settings.json`
  (`$XDG_CONFIG_HOME` or `~/.config` on Linux), the id being `FujuApplicationId`, else `FujuBundleIdentifier`, else the
  program's name. `""` keeps them for the run, as does a process with no home directory. In a container, point it at a
  volume.
- **Text.** The pages' text is laid out with HarfRust in the fonts the page has (`default.ttf` and the `FujuWebFont`
  items), as always. Text those fonts lack (Chinese, Japanese, Korean, emoji, other scripts) is drawn by the browser in
  its own fonts at a width the server gives it; the server measures it with HarfRust in the font files of
  `RemoteBrowserOptions.FontDirectories` (the system's font directories by default: `/usr/share/fonts` and the user's on
  Linux), trying Noto Sans CJK, Hiragino, PingFang, Yu Gothic, Microsoft YaHei and a few others first, and estimates
  what none of them covers by script: an em for an ideograph, a kana or a Hangul syllable, 1.2 em for an emoji (emoji
  are always estimated: each system draws its emoji at a size of its own), half an em for a letter. A server without
  font files (a minimal container) estimates everything.
- **Images** are decoded with Fuju's own decoders: PNG everywhere, and JPEG, WebP and GIF on Linux, whose native
  library carries their decoders (the macOS and Windows builds of `Fuju.Native` do not, so a server on those systems
  reads PNG only). BMP, TIFF, HEIC and the other formats only a system decoder reads are not decoded.

What a page shows differently from one a desktop application serves: text the page's fonts lack is placed at the
server's measurement or estimate instead of the desktop text system's (Core Text, DirectWrite), so its glyphs sit
differently inside the width the layout gave them (the layout itself is the server's either way); and images in a
format the server cannot decode do not show. Everything else (the page's own fonts, vector graphics, text fields,
popups, accessibility, the browser's clipboard, pickers and links) is the same. Measured in the Showcase's Typography
tab on macOS, the widest gap between the width the browser gives such a span by itself and the width the server gave
it is 3.5 px in Chromium and WebKit and 7.4 px in Firefox with the system's fonts, and 6.1 px in Chromium with no font
(estimates); Hebrew by estimate is 20% wider than Firefox draws it, and the span is narrowed to fit.

### Who may connect

Every request must carry the server's token (`?t=` in `server.Url`), and the page's WebSocket must come from the page's
own origin. There is no other authentication: **whoever has the address has the application**, as every one of its
users. Treat the address as a password, serve it over TLS (below), and put any login in front of it, in the proxy.

- `Address` and `Port`: where it listens. The loopback address (the default) serves this computer, including a proxy on
  it; `IPAddress.Any` serves the network, over plain HTTP, where a page is not a secure context (see the table above:
  no clipboard reads at other times, no File System Access pickers).
- `Token`: a fixed token (at least 16 characters of letters, digits, `-` and `_`, kept secret) instead of a new random
  one each start, so that the address stays the same across restarts and deployments. The random token is 18 bytes
  from the kernel's generator.
- `PublicOrigin`: the address browsers open when it is not the server's own, a reverse proxy's that takes TLS, such as
  `https://apps.example.com/showcase/`. `Url` is then this address with the token; the page's WebSocket must come from
  this origin, and the `Host` header is not checked (a proxy forwards its own name or the server's). Without it, the
  WebSocket's origin must be `http://` and the request's `Host`, and on the loopback address only `127.0.0.1`, `[::1]`
  and `localhost` are served, against DNS rebinding: a TLS proxy fails the first check and one that forwards the public
  name the second, so a proxy needs `PublicOrigin`.
- The proxy must forward WebSocket upgrades on the path `socket` under the application's path, and map that path to
  the server's root (the page's addresses are relative to it). With Caddy:
  `handle_path /showcase/* { reverse_proxy 127.0.0.1:8080 }`; with nginx: `location /showcase/ { proxy_pass
  http://127.0.0.1:8080/; proxy_http_version 1.1; proxy_set_header Upgrade $http_upgrade; proxy_set_header Connection
  "upgrade"; proxy_read_timeout 1h; }`.

### Limits

| | |
|---|---|
| Pages connected at once | `MaxConnections`, 100 by default; a page past it is told "The application serves as many pages as it can: try again later." |
| A request's head | 16 KB, within 10 seconds of connecting |
| A page's message | 64 KB |
| What a page sent and the UI thread has not yet taken | 16 MB, then that page's connection ends |
| What the application queued for a page and the page has not taken | 64 MB, then that page's connection ends |
| A page that answers no ping | 20 seconds, then its window closes |
| Clipboard text from a page | 8 M characters; other answers 4 M |
| Listen backlog | 64 connections |

### On Linux

The `linux-x64` and `linux-arm64` executables need only the C library: `ldd` lists `libc.so.6`, `libm.so.6` and
`libgcc_s.so.1`, and a running `linux-arm64` server with pages connected maps nothing else (no OpenSSL, ICU, fontconfig, FreeType,
X11 or Wayland). They need a glibc at least as new as the one they were built against, so build on (or in a container
of) the oldest system you deploy to. Fuju's `linux-x64` native library is built for x86-64-v3 (AVX2: Intel Haswell,
AMD Excavator and later). A container needs nothing but a base image with glibc:

```dockerfile
FROM ubuntu:26.04
COPY publish/ /app/
ENV SHOWCASE_ADDRESS=0.0.0.0 SHOWCASE_PORT=8080 SHOWCASE_SETTINGS=/data/
VOLUME /data
EXPOSE 8080
ENTRYPOINT ["/app/ShowcaseServer"]
```

Measured with `samples/ShowcaseServer` published with Native AOT:

| | `linux-arm64` | `linux-x64` | `osx-arm64` |
|---|---|---|---|
| Executable | 9.05 MiB (9,486,784 bytes) | 9.62 MiB (10,087,344 bytes) | 8.07 MiB (8,462,848 bytes); the desktop sample with the server is 8.83 MiB |
| `fuju-web/` | 568 KB | 568 KB | 568 KB |
| Memory, idle with no page / two pages | 29 MB / 29 MB resident | not measured | |
| Processor time in 60 s, no page / idle pages | 0.00 s / 0.00 s (two pages) | not measured | 0.00 s / 0.00 s (one page) |

(`linux-arm64` run in an `ubuntu:26.04` container with no fonts and no libssl, driven from browsers on the host. The
`linux-x64` executable was built and its `ldd` read, but not run: under Rosetta on an Apple silicon Mac, which has no
AVX or AVX2, the .NET runtime's start-up check stops it with "The current CPU is missing one or more of the required
instruction sets".)

## How it draws

- **Frames.** `DomPaintSink` writes each frame as one binary buffer of operations, and `js/fuju_domweb.core.js` applies
  it to the page. Nodes Fuju retains from the previous frame are kept as they are; a node Fuju paints only because
  something inside it changed (`IPaintSink.BeginNode`'s `contentChanged` is false) keeps its own elements, and only
  the nodes inside it that changed are sent; content whose resources did not change (paths, images, rasterized glyph
  runs) is not sent again. While the Showcase's busy ring turns, a frame is 211 bytes of operations instead of 625
  (one drawing operation instead of three, ten nodes kept); a scroll lays out the nodes from the list up to the root
  again, so its frames are the same either way. When the page cannot apply a frame, it logs the error once, refuses
  further frames, and the window repaints everything in the next frame.
- **Scene rendering is trimmed.** For a browser build the package sets `FujuSceneRendering=false`, so a Release publish
  carries none of Fuju's GPU scene code (`ImageAtlas`, `ColorGlyphAtlas`, `AtlasAllocator`,
  `DamageTracker`, `TrackingRenderer`, `PathTriangulator`, `PathStroker`, `BoundsTree`) and no WebGPU code or WGSL.
- **Text.** Fuju shapes and lays text out with HarfRust; each shaped run becomes positioned `<span>` elements in the
  same font, registered with the page as a `FontFace`, at the baseline HarfRust gave it. The browser shapes the span's
  text itself, so its glyphs and the gaps between them are the browser's; a span is split where HarfRust's positions
  diverge (a tab, a change of font or baseline, though never between letters that join), and its width is corrected
  to HarfRust's advance with letter-spacing. Spans are drawn with `text-rendering: geometricPrecision`, so their
  glyphs advance by the font's unhinted widths, as HarfRust's do (Chromium on Linux otherwise rounds each glyph's
  hinted advance to a whole pixel, 20 px over a line of the Showcase). Synthetic bold where letter-spacing would
  break a ligature apart is drawn a cluster per span at HarfRust's positions, each widened by padding after its glyphs;
  letters that join stay in one span, scaled horizontally (between 0.5 and 2) to HarfRust's width. Text in the
  browser's own fonts is measured by the browser with the kerning and the unhinted widths its spans are drawn with.
  Runs drawn without text (glyph runs from a canvas) are rasterized once into a 2D `<canvas>`, each glyph at the
  nearest quarter of a device pixel to its place in the node, its coverage corrected for its colour as Fuju's renderers
  correct it. A linear, radial, focal or sweep gradient fills the run's alpha mask in the node's coordinates. Its stops
  and placement can change without another glyph upload, unless its brightness changes enough for another correction.
  OpenType features and variable font axes are CSS `font-feature-settings` and `font-variation-settings`, on drawn
  text and native fields alike. A text's stroke is spans of its own with a `-webkit-text-stroke`, under or over those
  of its fill; a blurred stroke (a glow) is those spans with a `filter: blur()`.
- **Vector graphics and images.** Paths and icons are inline `<svg>` elements, with their dashes, caps, joins and
  linear, radial and focal gradients; a path filled or stroked with a sweep gradient or an image is a 2D `<canvas>`,
  since SVG has neither paint. Raster images and mutable bitmaps are 2D `<canvas>` elements. A bitmap's pixels are
  uploaded again at the end of a frame in which its version changed, even when no node painted it again (`Bitmap.Update`
  alone).
- **Clips.** A rounded-rectangle clip is an element with `overflow: clip` and a `border-radius`; a clip to a vector
  path (a node's `.Clip(shape)` with a path, `PaintContext.PushClip` with a path) is an element as large as the path's
  bounds whose `clip-path` refers to an SVG `<clipPath>` holding the path, with its fill rule as `clip-rule`. A path of
  several layers or colours is one `<path>` for each, which clip to their union. What a clip holds is placed inside its
  element, so clips, layers and transforms nest as they are pushed.
- **Transforms and layers.** A transform is an element with a CSS `matrix()`, rotations and skews included. A layer is
  an element with its opacity and blur, isolated from what is behind it; its blend mode is `mix-blend-mode`, and
  `LayerOperator.Plus` at full opacity is `plus-lighter`. For a mask or `BlendMode.HardMix`, the page draws the nearest
  enclosing layer (or the surface) from the retained elements onto a canvas. Porter-Duff operators use the canvas
  compositor. Luminance mattes, minimum, maximum, hard mix and partial opacity combine premultiplied colours inside
  the layer bounds. A change to a bitmap or a loaded font refreshes the composite too.
- **Native text input.** Plain `TextField`, `PasswordBox` and `TextArea` are browser `<input>` and `<textarea>` elements,
  with the browser's IME, selection, clipboard, password reveal and accessibility; a multiline field
  scrolls itself. Focus moves between them and the rest of the window without the window losing it, and the page's
  loss of focus reaches Fuju before the field's: when the page has the focus back, Fuju focuses the field again. A composition is reported to Fuju as it starts and ends, so
  composed text reaches the bound value as one edit and one undo step when it is committed; a composition Fuju ends
  (by setting the text or taking the focus) is ended in the browser without being reported back. An edit Fuju refuses or
  changes (a read-only field, a length limit, a binding that keeps or rewrites its text) leaves the field with Fuju's text;
  on a served page the answer comes a round trip later, and what was typed meanwhile stays, given to the
  application as one more edit.
- **Host conventions.** Fuju's `LayoutPass` stays the only layout; pointer and wheel input go through Fuju's dispatch;
  controls that are not native fields are exposed through an accessibility mirror (see below); `#fuju`,
  `data-fuju-window-id`, `data-fuju-popup-id`, `fuju:first-frame` and `fuju:error` are the DOM conventions
  `Fuju.WebView` and host templates expect.

## Accessibility

What assistive technology reads is a mirror of Fuju's accessibility tree: one transparent element per exposed node,
positioned over what Fuju draws, kept in a container (`.fuju-a11y`) after the painted elements, which are all
`aria-hidden` (they are drawing, and their text is drawn text: exposing both would read everything twice, and a painted
element cannot carry a role without breaking the ownership ARIA requires, a list box's options inside a scroll view's
elements for instance). So each node is exposed once:

- **Roles and states.** Each element is the HTML element of its role where there is one (`<button>`, `<input
  type="checkbox">`, `<input type="range">`, `<h1>`…`<h6>`), otherwise an element with the ARIA role. Only the states
  WAI-ARIA 1.2 gives the role are written (a toggle button is `aria-pressed`, a check box is checked natively, a switch
  is `aria-checked` and says its state once), and what ARIA in HTML forbids is left out. Items that are selected are a
  list box's options, items that expand a tree's items; a list that selects several is `aria-multiselectable`; a
  grid's rows and cells carry `aria-rowindex` and `aria-colindex` among all the rows of its source (only the rows shown
  are elements), its header cells are column headers; a menu's headers name its groups; a control that opens a popup
  names it with `aria-controls` while it is open. A popup's content follows the control that opened it. Names come
  from the content where the role is named by its content, otherwise from `aria-label`; a description that repeats the
  name is not written.
- **Text fields.** A field with inline tokens has a text box in the mirror with the token controls following it.
  A plain `TextField`, `PasswordBox`, `TextArea` or number box is its own `<input>` or
  `<textarea>`: named, described and given its role (a number box's is a spin button) on that element, never
  `aria-hidden`, and owned (`aria-owns`) by an empty element at its place in the mirror, so it is read where it is.
  No mirror element repeats it. A field that is part of a control and has no name of its own takes the control's: a
  number box named with `.AccessibleName` or `.LabelledBy` (a group around its field in Fuju's semantics) names its
  field, the spin button that has the focus.
- **Focus.** The focus assistive technology sees is Fuju's: a focused field has the page's focus itself, any other
  focused element's mirror element has it (`tabindex="-1"`, so the page's Tab order stays Fuju's). Keys reach Fuju from
  wherever the focus is in the window; on a mirror element other than a field, the browser's own action for Enter,
  Space, the arrows, Home, End, Page Up and Page Down is prevented, Fuju's applies. A screen reader's activation of
  a mirror element (a click, a change of a range's value) goes to Fuju as the node's action.
- **Updates in place.** The mirror is reconciled by node id each frame: typing, a composition or a change of state
  keeps every element (and the focus) where it is.
- **Announcements** (`AppWindow.Announce`) go through a live region the page keeps, polite or assertive.

Known limits:

- The checks read Chromium's own accessibility tree (through the DevTools Protocol); in Firefox and WebKit they read
  the mirror's DOM, which the browsers then map themselves. No screen reader is driven by the checks.
- A field is read in its place through `aria-owns`. That reading order is checked in Chromium's accessibility tree
  only; in Firefox and WebKit the checks see that each field is owned, not how the browser orders it.
- Only the rows of a virtualized list or table that are shown are elements; `aria-rowindex` and `aria-rowcount` say
  where they are among all of them.
- `AppWindow.HasAssistiveTechnology` is always `false`: a browser does not tell a page whether a screen reader reads
  it. The mirror is there for everyone.

## Measured text fidelity

`tools/verify/verify_text.py` compares every span of the Showcase's typography page (89 spans, 39 of them in the
bundled font without synthetic bold) with HarfRust's layout. For those 39, the width each browser gives a span before
correction differs from HarfRust's advance by at most 0.02 px in Chromium, 0.29 px in WebKit and 0.11 px in Firefox, on
macOS and on Linux alike. Text in the browser's own fonts (Hebrew, CJK, emoji) differs by at most 0.02 px on macOS and
0.3 px in Chromium on Linux, whose Hebrew fallback font kerns letters the page measures one by one. After correction
every span is within 0.11 px of HarfRust's width (0.14 px in Firefox on Linux), and every baseline within 0.01 px.
Synthetic bold (a weight the font does not have) is drawn narrower by the browsers than by HarfRust, which widens each
glyph: such a span is letter-spaced to HarfRust's width; a ligature (the Showcase's `ffi`) is a span of its own, padded
after its glyphs (0.6 px in Chromium), not scaled. Synthetic-bold Arabic (the Showcase's sample, in Noto Sans Arabic)
stays one span per word with its letters joined, scaled to HarfRust's width: by 7.6% to 11.9% in Chromium and WebKit,
and in Firefox, which emboldens with wider advances itself, by -1.2% to 2.5% on macOS and 1.7% to 5.5% on Linux.

## Known limitations

- **Custom shaders.** `IPaintSink.SupportsEffect` returns `false`; custom shader effects use the core's fallback.
  Opacity, rounded clips, `filter: blur(...)` and `backdrop-filter: blur(...)` are drawn directly.
- **Blending inside a transform, a path clip or a layer** mixes with what is drawn inside it only: the browser isolates
  such an element from what is behind it.
- **Image brushes over a GPU texture** paint nothing; those over a bitmap are drawn.
- **Strokes that do not scale** keep their width under the path's own scale, not under a transform around the path.
- **Text strokes** have the stroke's join in WebKit only: Chromium always draws mitred corners, Firefox round ones.
- **Backdrop blur inside a path clip** blurs only what is drawn inside the clip: an element with a `clip-path` is a
  backdrop root, so the blur does not reach what is behind the clip.
- **Text in the browser's own fonts.** Characters the bundled fonts lack (CJK, for instance) are drawn in the browser's
  fallback fonts, which HarfRust cannot read; their width comes from the browser's own measurement, so their glyphs
  are where the browser puts them, not where HarfRust would.
- **Synthetic bold over joined letters** (Arabic in a font without a bold) is scaled horizontally to HarfRust's width:
  letter-spacing, padding or a span per cluster would break the letters apart, so its glyphs are up to 12% wider than
  HarfRust's emboldened ones in Chromium and WebKit.
- **Rendering differences.** The browser rasterizes and antialiases text, SVG strokes and shadows itself, so pixels
  differ slightly from Fuju's GPU renderers.
- **External images.** `Fuju.Web`'s registry of external images (`globalThis.__fujuExternalImages`) is not supported.
- **Email and number fields** are `<input type="text">` with `inputmode="email"` or `inputmode="decimal"`, since
  browsers give `type="email"` and `type="number"` no selection API. A field asks for its keyboard with
  `.InputPurpose(TextInputPurpose.Email)`, and a number box asks for the decimal one itself; the browser does not check
  that what was typed is an address or a number.
- **Publishing through a symbolic link.** The .NET 11.0.100 WebAssembly SDK fails to publish a project reached through
  a symbolic link (on macOS, `/tmp` is one) outside the artifacts layout, with or without Fuju: `Source file
  '<project>/obj/Release/net11.0/_framework/<app>.<hash>.pdb' does not exist for framework asset materialization`.
  Publish from the real path (`cd -P`), with `UseArtifactsOutput`, or with `-p:DebugType=none`.
- **Scope.** No CSS layout, native scroll containers or browser-side paragraph measurement: layout and scroll offsets
  are Fuju's. Mobile virtual keyboards are not covered by the automated checks.

## Building and testing

[CONTRIBUTING.md](CONTRIBUTING.md) gives the steps: building, the unit tests as a Native AOT executable, the browser
checks in Chromium, Firefox and WebKit (`tools/verify`), and releasing.

## License

Apache License 2.0. See [LICENSE](LICENSE), [NOTICE](NOTICE) and [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES).
