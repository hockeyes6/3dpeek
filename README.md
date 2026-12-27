# 3DPeek

Browse STL and 3MF models in a standalone Windows viewer or the File Explorer preview pane. 3DPeek renders locally with Direct3D 11.

## Download for Windows

[Get the latest release](https://github.com/hockeyes6/3dpeek/releases/latest) for 64-bit Windows 10 or 11.

- Choose **3DPeek-Setup.exe** for the standalone viewer and file manager previews. After installation, open File Explorer, press **Alt+P** if the preview pane is hidden, and select a model. If Rusty Files was already running, quit and reopen it.
- Choose the **portable ZIP** for the viewer alone. Extract the entire archive and run **3DPeek.exe**. Keep the DLL next to the EXE.

Both downloads are unsigned. Windows may warn or block them.

## Browse models

- **Preview pane** in File Explorer, and in any file manager that hosts Windows preview handlers (Rusty Files does).
- **Viewer window** (Start menu > 3DPeek, or right-click a model > Open with): file list on the left, model on the right.

Open a model from **File > Open model** or choose **File > Open folder** to browse. You can also drag in a file or folder. To use the viewer without registering a preview handler, keep the built files `3DPeek.exe` and `3DPeek.Core.dll` together and launch the EXE directly.

The viewer starts in dark mode. **View > Dark mode** remembers your choice. Adjust the key light, ambient light and light direction in the sidebar. Choose a swatch or custom color to inspect the whole model in one color. **File colors** restores the original appearance without changing lighting. **Reset lighting and color** restores all defaults. These changes last for the session and leave your files and the shell preview untouched. **Help > About 3DPeek** shows the version.

| Action | Control |
|---|---|
| Rotate / pan / zoom | left drag / right drag or Shift+drag / wheel |
| Reset view | double-click |
| Next / previous file (viewer) | Down, Right, Space / Up, Left |
| Wireframe, reset, open, refresh, close (viewer) | Ctrl+W, Ctrl+R, Ctrl+O, F5, Esc |
| Open folder | Ctrl+Shift+O |

## Install, update, remove

Run **3DPeek-Setup.exe** from the release page.

- Installs for the current user only, to `%LOCALAPPDATA%\Programs\3DPeek`, without administrator rights. Default apps are not changed.
- Takes the place of any other STL or 3MF preview (Windows has its own for 3MF); removing 3DPeek brings that back.
- Update by running a newer setup. Remove it under Settings > Apps > Installed apps.
- For scripts: `/quiet`, `/dir:"folder"`, `/uninstall`.
- The installer is unsigned. Windows may show a publisher warning or block it.
- File Explorer may restrict previews for downloaded models. Only open models from a source you trust.

## Build

    powershell -ExecutionPolicy Bypass -File build.ps1

The build creates the standalone executable and DLL in **bin** and the installer and portable ZIP in **dist**. Raise the version in `src/Version.cs` before sharing a new build.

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

## License

3DPeek is available under the [MIT License](LICENSE). Keep the copyright and license notice with copies you distribute.
