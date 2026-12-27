# Builds dist\3DPeek-Setup.exe, the one file to share, with the compiler that ships with Windows.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$bin = "$root\bin"; $obj = "$root\obj"
New-Item -ItemType Directory -Force $bin, $obj | Out-Null

Add-Type -Namespace Peek3DBuild -Name Shader -MemberDefinition @'
[DllImport("d3dcompiler_47.dll")]
static extern int D3DCompile(byte[] src, IntPtr size, string name, IntPtr defines, IntPtr include, string entry, string target, uint flags, uint flags2, out IntPtr code, out IntPtr errors);
delegate IntPtr GetPtr(IntPtr self);
static IntPtr Call(IntPtr blob, int slot) {
    IntPtr fn = Marshal.ReadIntPtr(Marshal.ReadIntPtr(blob), slot * IntPtr.Size);
    return ((GetPtr)Marshal.GetDelegateForFunctionPointer(fn, typeof(GetPtr)))(blob);
}
public static byte[] Compile(byte[] src, string entry, string target) {
    IntPtr code, errors;
    int hr = D3DCompile(src, (IntPtr)src.Length, "scene.hlsl", IntPtr.Zero, IntPtr.Zero, entry, target, 1u << 15, 0, out code, out errors);
    if (hr < 0) throw new Exception(errors == IntPtr.Zero ? hr.ToString("X8") : Marshal.PtrToStringAnsi(Call(errors, 3)));
    byte[] result = new byte[(int)Call(code, 4)];
    Marshal.Copy(Call(code, 3), result, 0, result.Length);
    return result;
}
'@
$hlsl = [IO.File]::ReadAllBytes("$root\src\core\scene.hlsl")
$resources = foreach ($s in @(@('model.vs','ModelVS','vs_4_0'), @('model.ps','ModelPS','ps_4_0'), @('back.vs','BackVS','vs_4_0'), @('back.ps','BackPS','ps_4_0'))) {
    [IO.File]::WriteAllBytes("$obj\$($s[0])", [Peek3DBuild.Shader]::Compile($hlsl, $s[1], $s[2]))
    "/resource:$obj\$($s[0]),$($s[0])"
}

# The icon: a cube, drawn at each size.
Add-Type -AssemblyName System.Drawing
$frames = foreach ($n in 16, 24, 32, 48, 256) {
    $bmp = New-Object Drawing.Bitmap $n, $n
    $g = [Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $p = { param($x, $y) New-Object Drawing.PointF ($x * $n), ($y * $n) }
    $top = (& $p .5 .03), (& $p .94 .27), (& $p .5 .51), (& $p .06 .27)
    $left = (& $p .06 .27), (& $p .5 .51), (& $p .5 .97), (& $p .06 .73)
    $right = (& $p .94 .27), (& $p .5 .51), (& $p .5 .97), (& $p .94 .73)
    foreach ($f in @(@($top, '#9CC4EC'), @($left, '#4F86BF'), @($right, '#2C5A8C'))) {
        $brush = New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml($f[1]))
        $g.FillPolygon($brush, [Drawing.PointF[]]$f[0]); $brush.Dispose()
    }
    $m = New-Object IO.MemoryStream; $bmp.Save($m, 'Png'); $g.Dispose(); $bmp.Dispose()
    , @($n, $m.ToArray())
}
$ico = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $ico
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $w.Write([byte]($f[0] -band 255)); $w.Write([byte]($f[0] -band 255)); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$f[1].Length); $w.Write([uint32]$offset); $offset += $f[1].Length
}
foreach ($f in $frames) { $w.Write([byte[]]$f[1]) }
[IO.File]::WriteAllBytes("$obj\app.ico", $ico.ToArray())

$common = '/nologo', '/optimize+', '/unsafe+', '/platform:anycpu', '/warn:4', '/nowarn:0649', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll'
$app = "/win32manifest:$root\src\viewer\app.manifest", "/win32icon:$obj\app.ico"
$dist = "$root\dist"; New-Item -ItemType Directory -Force $dist | Out-Null
function Invoke-Csc { & $csc @args; if ($LASTEXITCODE) { throw "Compile failed" } }
Invoke-Csc @common /target:library "/out:$bin\3DPeek.Core.dll" @resources "$root\src\core\*.cs" "$root\src\handler\*.cs" "$root\src\Version.cs"
Invoke-Csc @common @app /target:winexe "/out:$bin\3DPeek.exe" "/r:$bin\3DPeek.Core.dll" "$root\src\viewer\*.cs" "$root\src\Version.cs"
Invoke-Csc @common /target:exe "/out:$bin\Tests.exe" "/r:$bin\3DPeek.Core.dll" /r:System.IO.Compression.dll "$root\src\tests\*.cs" "$root\src\Version.cs"
Invoke-Csc @common @app /target:winexe "/out:$dist\3DPeek-Setup.exe" /r:System.Management.dll "/resource:$bin\3DPeek.Core.dll,3DPeek.Core.dll" "/resource:$bin\3DPeek.exe,3DPeek.exe" "$root\src\setup\*.cs" "$root\src\Version.cs"
Get-ChildItem $bin, $dist -File | ForEach-Object { "{0}  {1:N0} bytes" -f $_.Name, $_.Length }
