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

# Supersampled viewfinder and isometric cube. Keep the corners crisp at small sizes.
Add-Type -AssemblyName System.Drawing
$frames = foreach ($n in 16, 20, 24, 32, 40, 48, 64, 96, 128, 256) {
    $large = New-Object Drawing.Bitmap 1024, 1024
    $g = [Drawing.Graphics]::FromImage($large)
    $g.ScaleTransform(8,8)
    $g.SmoothingMode = 'AntiAlias'
    $bg = New-Object Drawing.Drawing2D.GraphicsPath
    foreach($corner in @(@(2,2,180),@(82,2,270),@(82,82,0),@(2,82,90))){
        $bg.AddArc($corner[0],$corner[1],44,44,$corner[2],90)
    }
    $bg.CloseFigure()
    $brush = New-Object Drawing.Drawing2D.LinearGradientBrush ([Drawing.Point]::new(0,0)),([Drawing.Point]::new(128,128)),([Drawing.Color]::FromArgb(32,55,88)),([Drawing.Color]::FromArgb(8,17,38))
    $g.FillPath($brush,$bg)
    $brush.Dispose(); $bg.Dispose()
    $pen = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(206,247,255)), $(if($n -le 24){8}else{6})
    $pen.StartCap=$pen.EndCap='Round'
    $pen.LineJoin='Round'
    foreach ($x in 1,-1) {foreach($y in 1,-1) {
        $g.DrawLines($pen,[Drawing.Point[]]@([Drawing.Point]::new((64+30*$x),(64+46*$y)),[Drawing.Point]::new((64+46*$x),(64+46*$y)),[Drawing.Point]::new((64+46*$x),(64+30*$y))))
    }}
    $pen.Dispose()
    foreach ($face in @(
        @('#7DFFF1','#42DCEF',64,21,102,41,64,61,26,41),
        @('#36C6FF','#2174F2',26,45,62,65,62,107,26,86),
        @('#447CFB','#6544DA',66,65,102,45,102,86,66,107))) {
        $pts = foreach($j in 2,4,6,8){ [Drawing.Point]::new($face[$j],$face[$j+1]) }
        $brush = New-Object Drawing.Drawing2D.LinearGradientBrush ([Drawing.Point]::new(64,([Math]::Min($face[3],$face[5])-1))),([Drawing.Point]::new(64,([Math]::Max($face[7],$face[9])+1))),([Drawing.ColorTranslator]::FromHtml($face[0])),([Drawing.ColorTranslator]::FromHtml($face[1]))
        $brush.WrapMode = [Drawing.Drawing2D.WrapMode]::TileFlipY
        $g.FillPolygon($brush,[Drawing.Point[]]$pts); $brush.Dispose()
    }
    $g.Dispose()
    $bmp = New-Object Drawing.Bitmap $n, $n
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $g.DrawImage($large,0,0,$n,$n); $large.Dispose()
    $m = New-Object IO.MemoryStream; $bmp.Save($m, 'Png'); $g.Dispose(); $bmp.Dispose()
    if ($n -eq 128) { [IO.File]::WriteAllBytes("$obj\mark.png", $m.ToArray()) }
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
Invoke-Csc @common @app /target:winexe "/out:$bin\3DPeek.exe" "/resource:$obj\mark.png,mark.png" "/r:$bin\3DPeek.Core.dll" "$root\src\viewer\*.cs" "$root\src\Version.cs"
Invoke-Csc @common /target:exe "/out:$bin\Tests.exe" "/r:$bin\3DPeek.Core.dll" /r:System.IO.Compression.dll "$root\src\tests\*.cs" "$root\src\Version.cs"
Invoke-Csc @common @app /target:winexe "/out:$dist\3DPeek-Setup.exe" /r:System.Management.dll "/resource:$bin\3DPeek.Core.dll,3DPeek.Core.dll" "/resource:$bin\3DPeek.exe,3DPeek.exe" "/resource:$root\LICENSE,LICENSE" "$root\src\setup\*.cs" "$root\src\Version.cs"
$version = [Reflection.AssemblyName]::GetAssemblyName("$bin\3DPeek.exe").Version.ToString(3)
Compress-Archive -LiteralPath "$bin\3DPeek.exe", "$bin\3DPeek.Core.dll", "$root\LICENSE" -DestinationPath "$dist\3DPeek-$version-portable.zip" -Force
Get-ChildItem $bin, $dist -File | ForEach-Object { "{0}  {1:N0} bytes" -f $_.Name, $_.Length }
