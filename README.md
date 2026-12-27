# 3DPeek

Fast STL and 3MF previews for Windows, with nothing to download: it uses Direct3D 11 and the C# compiler built into Windows.

- **Preview pane** in File Explorer, and in any file manager that hosts Windows preview handlers (Rusty Files does).
- **Viewer window** (Start menu > 3DPeek, or right-click a model > Open with): file list on the left, model on the right.

| Action | Control |
|---|---|
| Rotate / pan / zoom | left drag / right drag or Shift+drag / wheel |
| Reset view | double-click |
| Next / previous file (viewer) | Down, Right, Space / Up, Left |
| Wireframe, reset, open, refresh, close (viewer) | Ctrl+W, Ctrl+R, Ctrl+O, F5, Esc |

## Install, update, remove

Run `dist\3DPeek-Setup.exe`. That one file is also what to share. It needs Windows 10 or 11, 64-bit.

- Installs for the current user only, to `%LOCALAPPDATA%\Programs\3DPeek`, without administrator rights. Default apps are not changed.
- Takes the place of any other STL or 3MF preview (Windows has its own for 3MF); removing 3DPeek brings that back.
- Update by running a newer setup. Remove it under Settings > Apps > Installed apps.
- For scripts: `/quiet`, `/dir:"folder"`, `/uninstall`.
- The file is not signed, so Windows warns about an unknown publisher: More info > Run anyway. PCs with Smart App Control turned on refuse it.
- File Explorer asks before previewing files that came from the internet: click Preview anyway, or tick Unblock in the file's Properties.

## Build

    powershell -ExecutionPolicy Bypass -File build.ps1

Raise the version in `src/Version.cs` before sharing a new build.

## 3MF

Shows every object where it sits on the plate, in its filament colour (Bambu Studio, OrcaSlicer) or the colour stored in the file;
files without colours use the standard blue. Modifiers, support blockers and cut-out parts are left out.
Limits: brush-painted triangles get one colour each, textures and PrusaSlicer filament colours are not read,
and sliced files that hold only G-code have no model to show.

## Tests

    bin\Tests.exe parse                        file reading, including damaged files
    bin\Tests.exe 3mf                          same for 3MF: assemblies, colours, damaged files
    bin\Tests.exe compare  <expected.txt>      real 3MF files against numbers from another reader
    bin\Tests.exe render   <folder> <out.png>  contact sheet
    bin\Tests.exe explorer <folder>            speed and leaks, in process
    bin\Tests.exe prevhost <folder>            same, through Windows' real preview host (install first)
                                               add stl or 3mf at the end for one type only
    bin\Tests.exe pane     <folder> <out.png>  Windows' own Explorer view and preview pane (install first)
    bin\Tests.exe mouse    <file> <out.png>    rotate, zoom, resize in the real host

## Layout

- `src/core` STL reading (`Mesh.cs`), 3MF reading (`ThreeMf.cs`), Direct3D (`Gpu.cs`), camera and view (`View.cs`), prefetching (`Folder.cs`), shaders
- `src/handler` the preview handler, and `KeepWarm.cs`, which keeps its process alive between files
- `src/viewer` the standalone window
- `src/setup` the installer, which carries the other files inside it
