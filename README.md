# MTFileBrowser

MTFileBrowser 是一款 Windows 多标签文件管理器，支持收藏、目录搜索、系统原生右键菜单、文件预览和压缩包浏览。

## 下载和运行

从 [GitHub Releases](https://github.com/CatWww623/MTFileBrwoser/releases/latest) 下载 Windows x64 便携压缩包，解压到有写权限的文件夹，双击 `MTFileBrowser.exe`。发行包自带 .NET 运行时。发行包在 Windows 11 x64 上验证。

程序首次运行时会创建 `data` 目录来保存设置、收藏、标签和索引。系统目录接管默认关闭，可从设置启用或恢复 Windows 默认行为。启用接管后，请先恢复系统默认再移动程序。

## 功能

- 多标签浏览、收藏分组、会话恢复与快捷键导航。
- 当前目录筛选、子目录搜索和本地索引。
- 批量文件操作、Windows 原生右键菜单和回收站删除日期排序。
- 文本、图片、PDF、媒体和常见 Office 格式的内容预览，支持浏览 ZIP、7z、RAR 和 TAR。

## 从源码构建

在 Windows 上安装 .NET 10 SDK，以 PowerShell 7 运行以下命令。

```powershell
./build.ps1
./verify.ps1
./build.ps1 -Publish
```

发布脚本默认输出到 `artifacts/portable`。也可以用 `./setup.ps1` 把 .NET 10 SDK 安装到项目的 `.tools` 目录。

## 许可

MTFileBrowser 源码采用 [MIT 许可](LICENSE)。SharpCompress 和 Unihan 数据各自的许可见 [licenses](licenses)。自包含发行包同时附带 .NET 运行时的许可和第三方声明。
