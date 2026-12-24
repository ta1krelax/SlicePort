# SlicePort

Windows 上的 Xradia 图像转换工具。将重构后的 `.txm` 导出为 TIFF 序列或多页 TIFF，保留原始像素值、位深和行列顺序。中文界面，离线运行。

**[下载 Windows x64 版 SlicePort.exe](https://github.com/ta1krelax/SlicePort/releases/latest/download/SlicePort.exe)** · [版本记录](https://github.com/ta1krelax/SlicePort/releases) · [使用说明](使用说明.txt)

需要 64 位 Windows 10 或 11 和 .NET Framework 4.8。下载后双击 EXE，无需安装 Python 或其他图像库。当前发行文件未经代码签名。

## 批量导出

1. 点击 **选择文件**，用 Ctrl 或 Shift 多选。也可点击 **选文件夹** 导入目录里的全部 `.txm`，勾选 **含子目录** 可递归扫描。支持直接拖入文件或文件夹。
2. 每次重新选择输入，输出位置自动跟随。单选或多选文件时使用首个文件所在的目录，选择文件夹时使用该文件夹。需要另存时，可在选好输入后修改输出位置。切换 **含子目录** 会保留手动设置的位置。
3. 保留 **TIFF 序列**，点击 **开始批量转换**。队列按完整路径排序并去重，每次只转换一个文件，每个文件导出全部切片。
4. 绿色进度条显示当前文件，蓝色进度条显示整批处理进度。后者按预计像素字节数加权。可随时暂停、继续或取消。
5. 转换后点击 **打开目录**，查看各自的 TIFF 和批次记录。相同文件名自动追加序号，保留已有结果。

两份输入 `rock_A.txm` 和 `rock_B.txm` 会得到如下目录结构。

```text
输出目录/
├── rock_A_TIFF/
│   ├── Slice_000001.tif
│   ├── Slice_000002.tif
│   ├── …
│   └── Info.txt
├── rock_B_TIFF/
│   ├── Slice_000001.tif
│   ├── …
│   └── Info.txt
└── SlicePort_yyyyMMdd_HHmmss_fff.txt
```

读取失败的文件会标记并跳过。转换中途遇到文件错误会记录原因并继续处理下一项。整体进度表示处理进度，是否全部转换成功请看成功和失败计数。批次记录包含本机输入与输出路径，分享前请检查内容。

## 格式和内存

- 单选文件时可以预览任意一层，指定首尾编号。预览的对比度调整只影响显示。
- 支持采用 OLE 结构的 Xradia 文件，像素类型为 UInt16 或 Float32，单层小于 2 GiB。支持显式选择 `.txrm` 投影或 `.xrm` 图像。投影按原始帧导出，不进行三维重构。
- 输出为无压缩灰度 TIFF。选择多页模式时，每个源文件单独生成一个 `Stack.tif`。超出经典 TIFF 容量时自动使用 BigTIFF，请确认后续软件支持。有效的 PixelSize 用于写入 X/Y 分辨率，其余部分标定信息见 `Info.txt`。请保留源文件。
- 分块读取、并行写入，自动检测处理器数量和系统内存，动态调整预读量。可用内存过低时自动等待。开始前检查整批空间，写入时持续检查剩余空间。
- 取消后，已完成的 TIFF 保留，未完成的多页文件会清理。未开始的文件不会继续转换。

## 构建和测试

在源码目录打开 Windows PowerShell 或 PowerShell，执行以下命令即可生成 `SlicePort.exe`。项目使用系统自带的 .NET Framework C# 编译器和 WPF，图标与 XAML 均嵌入 EXE。

```powershell
.\build.ps1
```

以下测试在独立的 `tests/scratch-*` 目录生成少量模拟数据，并运行窗口中的批处理流程。覆盖目录扫描、递归、多选去重、同名目录、损坏输入和批次记录。

```powershell
.\tests\smoke.ps1
```

如需独立逐页核对真实数据，可另行安装 Python、olefile、numpy 和 tifffile。在 `tests` 目录运行以下命令。该脚本适用于含有效 PixelSize 的样本，末尾可再传入起止编号。

```powershell
python -c "from verify import verify,Path; verify(r'D:\CT\scan.txm',Path(r'D:\CT\scan_TIFF'))"
```

格式读取参考了 [DXchange 的 Xradia 读取逻辑](https://dxchange.readthedocs.io/en/latest/_modules/dxchange/reader.html) 及 [Xradia TXM 文件格式说明](https://www.paulbourke.net/dataformats/txm/)。
