param([string]$OutputDirectory = (Join-Path $PSScriptRoot '..\src\MTFileBrowser.App\Assets'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing.Common

function New-BackPath()
{
    $path = [Drawing.Drawing2D.GraphicsPath]::new()
    $path.StartFigure()
    $path.AddLine(32, 88, 32, 69)
    $path.AddBezier(32, 69, 32, 57, 39, 50, 51, 50)
    $path.AddLine(51, 50, 94, 50)
    $path.AddBezier(94, 50, 102, 50, 106, 54, 112, 61)
    $path.AddLine(112, 61, 125, 76)
    $path.AddLine(125, 76, 211, 76)
    $path.AddBezier(211, 76, 224, 76, 231, 83, 231, 96)
    $path.AddLine(231, 96, 231, 201)
    $path.AddBezier(231, 201, 231, 214, 224, 221, 210, 221)
    $path.AddLine(210, 221, 48, 221)
    $path.AddBezier(48, 221, 36, 221, 29, 213, 29, 201)
    $path.AddLine(29, 201, 32, 88)
    $path.CloseFigure()
    return $path
}

function New-FacePath()
{
    $path = [Drawing.Drawing2D.GraphicsPath]::new()
    $path.StartFigure()
    $path.AddLine(38, 103, 224, 103)
    $path.AddBezier(224, 103, 237, 103, 243, 111, 240, 124)
    $path.AddLine(240, 124, 224, 204)
    $path.AddBezier(224, 204, 222, 217, 215, 224, 201, 224)
    $path.AddLine(201, 224, 55, 224)
    $path.AddBezier(55, 224, 41, 224, 34, 217, 32, 204)
    $path.AddLine(32, 204, 20, 125)
    $path.AddBezier(20, 125, 18, 112, 24, 103, 38, 103)
    $path.CloseFigure()
    return $path
}

function New-RoundedPath([single]$X, [single]$Y, [single]$Width, [single]$Height, [single]$Radius)
{
    $path = [Drawing.Drawing2D.GraphicsPath]::new()
    $diameter = $Radius * 2
    $path.AddArc($X, $Y, $diameter, $diameter, 180, 90)
    $path.AddArc(($X + $Width - $diameter), $Y, $diameter, $diameter, 270, 90)
    $path.AddArc(($X + $Width - $diameter), ($Y + $Height - $diameter), $diameter, $diameter, 0, 90)
    $path.AddArc($X, ($Y + $Height - $diameter), $diameter, $diameter, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-Gradient([single]$X1, [single]$Y1, [single]$X2, [single]$Y2, [Drawing.Color]$Start, [Drawing.Color]$End)
{
    return [Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.PointF]::new($X1, $Y1), [Drawing.PointF]::new($X2, $Y2), $Start, $End)
}

function Get-SizedPng([Drawing.Bitmap]$Source, [int]$Size)
{
    $bitmap = [Drawing.Bitmap]::new($Size, $Size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $stream = [IO.MemoryStream]::new()
    try
    {
        $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
        $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.DrawImage($Source, [Drawing.Rectangle]::new(0, 0, $Size, $Size))
        $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
        return ,$stream.ToArray()
    }
    finally
    {
        $stream.Dispose()
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
$source = [Drawing.Bitmap]::new(1024, 1024, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
$graphics = [Drawing.Graphics]::FromImage($source)
$resources = [Collections.Generic.List[IDisposable]]::new()
try
{
    $graphics.Clear([Drawing.Color]::Transparent)
    $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.ScaleTransform(4, 4)
    # 透明底和柔和阴影，保证深浅主题下都有清晰轮廓。
    $shadow = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(3, 29, 18, 72))
    $resources.Add($shadow)
    for ($index = 9; $index -gt 0; $index--)
    {
        $graphics.FillEllipse($shadow, [single](35 - $index), [single](210 - $index / 2), [single](193 + $index * 2), [single](15 + $index))
    }
    $back = New-BackPath
    $backBrush = New-Gradient 35 54 227 216 ([Drawing.Color]::FromArgb(112, 75, 239)) ([Drawing.Color]::FromArgb(232, 70, 156))
    $resources.Add($back)
    $resources.Add($backBrush)
    $graphics.FillPath($backBrush, $back)
    # 三张错位的彩色标签页。
    $tabs = @(
        @(70, 37, 67, 75, 12, '#64FADD', '#17AAEE'),
        @(121, 49, 66, 69, 12, '#FFB175', '#F655A9'),
        @(169, 65, 49, 57, 11, '#F2A9FF', '#9A53FA')
    )
    foreach ($tab in $tabs)
    {
        $path = New-RoundedPath $tab[0] $tab[1] $tab[2] $tab[3] $tab[4]
        $brush = New-Gradient $tab[0] $tab[1] ($tab[0] + $tab[2]) ($tab[1] + $tab[3]) ([Drawing.ColorTranslator]::FromHtml($tab[5])) ([Drawing.ColorTranslator]::FromHtml($tab[6]))
        $resources.Add($path)
        $resources.Add($brush)
        $graphics.FillPath($brush, $path)
    }
    $face = New-FacePath
    $faceBrush = New-Gradient 22 108 234 221 ([Drawing.Color]::Cyan) ([Drawing.Color]::Magenta)
    $blend = [Drawing.Drawing2D.ColorBlend]::new(4)
    $blend.Colors = [Drawing.Color[]]@([Drawing.Color]::FromArgb(24, 216, 240), [Drawing.Color]::FromArgb(65, 125, 255), [Drawing.Color]::FromArgb(150, 70, 247), [Drawing.Color]::FromArgb(255, 79, 158))
    $blend.Positions = [single[]]@(0, 0.36, 0.7, 1)
    $faceBrush.InterpolationColors = $blend
    $edge = [Drawing.Pen]::new([Drawing.Color]::FromArgb(80, 255, 255, 255), [single]1.2)
    $resources.Add($face)
    $resources.Add($faceBrush)
    $resources.Add($edge)
    $graphics.FillPath($faceBrush, $face)
    $graphics.DrawPath($edge, $face)
    $gloss = [Drawing.Pen]::new([Drawing.Color]::FromArgb(80, 255, 255, 255), [single]2.2)
    $resources.Add($gloss)
    $gloss.StartCap = [Drawing.Drawing2D.LineCap]::Round
    $gloss.EndCap = [Drawing.Drawing2D.LineCap]::Round
    $graphics.DrawLine($gloss, 43, 114, 208, 114)
    # 字母由几何笔画构成，不依赖字体安装。
    $letter = [Drawing.Pen]::new([Drawing.Color]::FromArgb(240, 255, 255, 255), [single]10)
    $resources.Add($letter)
    $letter.StartCap = [Drawing.Drawing2D.LineCap]::Round
    $letter.EndCap = [Drawing.Drawing2D.LineCap]::Round
    $letter.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
    $graphics.DrawLines($letter, [Drawing.PointF[]]@([Drawing.PointF]::new(85, 183), [Drawing.PointF]::new(85, 142), [Drawing.PointF]::new(111, 165), [Drawing.PointF]::new(137, 142), [Drawing.PointF]::new(137, 183)))
    $sparkle = [Drawing.Drawing2D.GraphicsPath]::new()
    $white = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(245, 255, 255, 255))
    $resources.Add($sparkle)
    $resources.Add($white)
    $sparkle.AddPolygon([Drawing.PointF[]]@([Drawing.PointF]::new(187, 135), [Drawing.PointF]::new(191, 147), [Drawing.PointF]::new(203, 151), [Drawing.PointF]::new(191, 155), [Drawing.PointF]::new(187, 167), [Drawing.PointF]::new(183, 155), [Drawing.PointF]::new(171, 151), [Drawing.PointF]::new(183, 147)))
    $graphics.FillPath($white, $sparkle)
    [IO.File]::WriteAllBytes((Join-Path $OutputDirectory 'App.png'), (Get-SizedPng $source 512))
    $sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
    $images = [Collections.Generic.List[byte[]]]::new()
    foreach ($size in $sizes)
    {
        $images.Add((Get-SizedPng $source $size))
    }
    $writer = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $OutputDirectory 'App.ico')))
    try
    {
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]$sizes.Count)
        $offset = 6 + $sizes.Count * 16
        for ($index = 0; $index -lt $sizes.Count; $index++)
        {
            $dimension = if ($sizes[$index] -eq 256) { 0 } else { $sizes[$index] }
            $writer.Write([byte]$dimension)
            $writer.Write([byte]$dimension)
            $writer.Write([byte]0)
            $writer.Write([byte]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([int]$images[$index].Length)
            $writer.Write([int]$offset)
            $offset += $images[$index].Length
        }
        foreach ($image in $images)
        {
            $writer.Write([byte[]]$image)
        }
    }
    finally
    {
        $writer.Dispose()
    }
}
finally
{
    foreach ($resource in $resources)
    {
        $resource.Dispose()
    }
    $graphics.Dispose()
    $source.Dispose()
}
Write-Output ('炫彩图标已生成：' + $OutputDirectory)
