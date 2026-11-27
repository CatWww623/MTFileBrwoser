param([Parameter(Mandatory)][string]$UnihanZip, [Parameter(Mandatory)][string]$UnicodeLicense)
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$table = [Collections.Generic.SortedDictionary[int,uint32]]::new()
$archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $UnihanZip).Path)
try
{
    $reader = [IO.StreamReader]::new($archive.GetEntry('Unihan_Readings.txt').Open(), $utf8)
    try
    {
        while ($null -ne ($line = $reader.ReadLine()))
        {
            $fields = $line.Split("`t")
            if ($fields.Length -ne 3 -or $fields[1] -notin 'kMandarin', 'kHanyuPinlu') { continue }
            $point = [Convert]::ToInt32($fields[0].Substring(2), 16)
            [uint32]$mask = 0
            [void]$table.TryGetValue($point, [ref]$mask)
            $readings = [regex]::Replace($fields[2], '\(\d+\)', '').Split(' ', [StringSplitOptions]::RemoveEmptyEntries)
            foreach ($reading in $readings)
            {
                $initial = [int]($reading.ToLowerInvariant().Normalize([Text.NormalizationForm]::FormD)[0])
                if ($initial -ge 97 -and $initial -le 122) { $mask = $mask -bor [uint32](1 -shl ($initial - 97)) }
            }
            if ($mask -ne 0) { $table[$point] = $mask }
        }
    }
    finally { $reader.Dispose() }
}
finally { $archive.Dispose() }
if ($table.Count -lt 40000) { throw "拼音字表条目不足：$($table.Count)" }

$assets = Join-Path $PSScriptRoot '../src/MTFileBrowser.App/Assets'
$stream = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new([IO.Compression.BrotliStream]::new($stream, [IO.Compression.CompressionLevel]::SmallestSize, $true))
try
{
    $writer.Write([int]$table.Count)
    foreach ($pair in $table.GetEnumerator())
    {
        $writer.Write([int]$pair.Key)
        $writer.Write([uint32]$pair.Value)
    }
}
finally { $writer.Dispose() }
[IO.File]::WriteAllBytes((Join-Path $assets 'PinyinInitials.br'), $stream.ToArray())
$license = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $UnicodeLicense).Path, $utf8)
$license = "Unihan 17.0.0: kMandarin, kHanyuPinlu`r`nhttps://www.unicode.org/Public/17.0.0/ucd/Unihan.zip`r`n`r`n" + $license.Replace("`r`n", "`n").Replace("`n", "`r`n")
[IO.File]::WriteAllText((Join-Path $assets 'Unihan-LICENSE.txt'), $license, $utf8)
"已生成 $($table.Count) 个汉字首字母条目，压缩后 $($stream.Length) 字节。"
