# 3DPeek

A free STL and 3MF viewer for **64-bit Windows 10 and 11**. Select a model in File Explorer or Rusty Files, then use the arrow keys to flip through a folder. Rotate and zoom right in the preview pane, or open the standalone viewer to adjust lighting and color. 3DPeek renders locally using Direct3D 11 and leaves your models unchanged.

## Download for Windows

**[Get the latest release](https://github.com/hockeyes6/3dpeek/releases/latest)** · [All releases](https://github.com/hockeyes6/3dpeek/releases) · [Report a problem](https://github.com/hockeyes6/3dpeek/issues/new/choose)

Choose one download. You don't need a GitHub account or the source code.

| I want to… | Download v1.1.0 | First steps |
| --- | --- | --- |
| Preview models in my file manager and use the viewer | **[Windows installer](https://github.com/hockeyes6/3dpeek/releases/download/v1.1.0/3DPeek-Setup.exe)** | Run setup. In File Explorer, press **Alt+P** if the pane is hidden, then select a model. Restart Rusty Files if it was open. |
| Try the viewer without installing anything | **[Portable ZIP](https://github.com/hockeyes6/3dpeek/releases/download/v1.1.0/3DPeek-1.1.0-portable.zip)** | Right-click the ZIP, choose **Extract All**, then open **3DPeek.exe** in the extracted folder. Keep the DLL beside it. |

The installer replaces existing STL and 3MF preview handlers for your account. Your default apps stay the same. The portable version leaves file manager previews alone.

**Windows may show an unknown publisher warning or block the app.** Both downloads are unsigned. Only use files you trust. You can [check your download](#check-your-download) against the published release.

## Try a model

Download either version of this sample vase. Drag it into 3DPeek, then drag with the left mouse button to rotate, scroll to zoom, or double-click to reset. Download both to the same folder and press **Down** in the viewer to compare them.

| [Download Twist.stl](https://raw.githubusercontent.com/hockeyes6/3dpeek/main/examples/Twist.stl) | [Download Twist.3mf](https://raw.githubusercontent.com/hockeyes6/3dpeek/main/examples/Twist.3mf) |
| --- | --- |
| ![STL preview of a fluted blue vase](examples/stl.png) | ![3MF preview of the same vase with teal and ivory stripes and a coral rim](examples/3mf.png) |

Both pictures come from the 3DPeek renderer. The STL shows geometry in the default color. The 3MF includes material colors.

## Browse models

- **Preview pane** in File Explorer, and in any file manager that hosts Windows preview handlers (Rusty Files does).
- **Viewer window** (Start menu > 3DPeek, or right-click a model > Open with): file list on the left, model on the right.

Open a model from **File > Open model** or choose **File > Open folder** to browse. You can also drag in a file or folder.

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

## Troubleshooting

- **No preview pane?** Use the installer for previews. In File Explorer, turn on the preview pane and check **Folder Options > View > Show preview handlers in preview pane**. Quit and reopen Rusty Files after installing.
- **Only downloaded files have blank previews?** Windows can restrict previews of internet downloads. For a model you trust, try opening it in the standalone viewer.
- **Missing DLL?** Extract the entire portable ZIP again. Moving only the EXE breaks the viewer.
- **A 3MF won't display?** A sliced file may contain only printer instructions. Try the original project containing the model instead.

Still stuck? [Report a problem](https://github.com/hockeyes6/3dpeek/issues/new/choose) with your Windows version and what happened. Issues are public. Remove personal information from screenshots and share only models you have permission to publish.

## Check your download

For v1.1.0, open PowerShell in the folder containing your download and run the matching command.

~~~powershell
Get-FileHash .\3DPeek-Setup.exe -Algorithm SHA256
Get-FileHash .\3DPeek-1.1.0-portable.zip -Algorithm SHA256
~~~

| File | SHA-256 |
| --- | --- |
| 3DPeek-Setup.exe | `bdfe251438a5420c12f577f5f7d281754dadf8efb9e54a6207150e0351629e31` |
| 3DPeek-1.1.0-portable.zip | `031e2da886b7f70222aca5f36688f9b8d92a76d51900fefa43bea3e08a5586df` |

Uppercase and lowercase letters are equivalent. If the hash differs, don't run the file. A matching hash confirms the file matches this release. It doesn't verify the publisher's identity.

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
