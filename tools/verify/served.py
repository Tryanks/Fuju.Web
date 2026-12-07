"""Runs a check against a page an application serves, the application started afresh for it (see README.md):

    python3 tools/verify/served.py <application> <check.py> [the check's arguments]

starts <application> (samples/ShowcaseServer's or samples/ShowcaseDesktop's executable), waits for the address it prints
(``SHOWCASE_URL <url>``), runs the check with that address in place of a ``wwwroot``, stops the application, and exits
with the check's status."""

import subprocess
import sys
import threading


def main():
    if len(sys.argv) < 3:
        sys.exit(__doc__)
    application, check, check_args = sys.argv[1], sys.argv[2], sys.argv[3:]
    server = subprocess.Popen([application], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    url = []
    found = threading.Event()

    def read():
        # The application's output, echoed, until it ends; the address is taken from the first SHOWCASE_URL line.
        for line in server.stdout:
            if not url and line.startswith("SHOWCASE_URL "):
                url.append(line.split()[1])
                found.set()
            else:
                print("server:", line, end="", flush=True)
        found.set()

    threading.Thread(target=read, daemon=True).start()
    try:
        if not found.wait(120) or not url:
            print(f"{application} printed no SHOWCASE_URL", file=sys.stderr)
            return 2
        return subprocess.call([sys.executable, check, url[0], *check_args])
    finally:
        server.terminate()
        try:
            server.wait(10)
        except subprocess.TimeoutExpired:
            server.kill()


if __name__ == "__main__":
    sys.exit(main())
