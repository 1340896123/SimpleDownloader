# WinForms migration reference

These sources preserve the previous desktop UI and its UI automation checks for reference. They are excluded from all active projects. The supported entry points are now `build-qt.ps1`, Qt Test at `qt/tests/`, and the .NET checks project using `BackendChecks.cs`.

Do not run the archived automation scripts: they target controls and output folders from the old WinForms application. All current interface tests run only at 1920×1080.
