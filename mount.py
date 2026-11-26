"""Launch the Windows WebDAV drive menu from a local build."""

from pathlib import Path
import subprocess


if __name__ == "__main__":
    application = Path(__file__).resolve().parent / "dist" / "EasyMount" / "EasyMount.exe"
    if not application.is_file():
        raise SystemExit("Сначала соберите EasyMount.exe с помощью build.ps1.")
    raise SystemExit(subprocess.call([str(application)]))
