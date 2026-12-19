# CYEKSoundFactory 音效工厂

Windows x64 个人音效工作台 · **v0.1beta 测试版**

[下载 Windows x64 软件包](https://github.com/1192847475-rgb/CYEKSoundFactory/releases/download/v0.1beta/CYEKSoundFactory-v0.1beta-win-x64.zip) · [版本说明](https://github.com/1192847475-rgb/CYEKSoundFactory/releases/tag/v0.1beta)

解压全部文件到自己有写入权限的文件夹，双击 CYEKSoundFactory.exe。需要 [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)。GitHub 的 Source code 压缩包仅含开发源文件。

自行编译后打开 `dist\CYEKSoundFactory.exe`。依赖同目录的 DLL 和 .NET 8 桌面运行时，移动时请保留整个 dist 文件夹。程序不改写原素材。右上角的文件夹按钮打开拖出目录，F1 查看快捷键。

默认最大化显示，素材库在上，预览和加工左右排列。点标题栏「半屏」靠左，Shift + 单击靠右，双击标题栏空白处恢复最大化。窄窗口把预览与加工上下排列，可用「素材库」按钮展开目录。拖动分隔条调整各区大小。

## v0.1beta 的工作区与更新

- 选中音效后默认自动试听。启动索引不会自行播放，加工区播放时浏览素材也不会打断它。可在设置中关闭自动试听。
- 右上双表显示监听音量之前的 400 ms 瞬时响度（LUFS-M）和采样峰值（界面简写 ds，数值以数字满刻度为参照，带显示衰减）。按 48 kHz 双声道输出计算，非整段综合响度或真峰值。参考 [ITU-R BS.1770](https://www.itu.int/rec/R-REC-BS.1770) 和 [EBU 3341](https://tech.ebu.ch/publications/tech3341)。
- 「布局」里可选 70% 至 125% 的界面缩放。分隔条位置、目录栏宽度和显隐分宽窄模式分别保存。设置中可重新打开启动说明。
- 点击左上角软件名检查 GitHub Releases（包括测试版）。默认也会在启动后检查，可在设置中关闭。检查仅请求公开版本信息，不上传素材或设置。更新时先核对 SHA-256 和文件清单，经确认后备份并覆盖软件，再自动重启。
- 数据保存在本机 %LOCALAPPDATA%\CYEKSoundFactory。更新前在 UpdateBackup 中保存库设置与当前加工输入及参数，正常自动重启后恢复。库索引会重扫，原磁盘文件和 Renders 输出保留。换电脑后需重新指定本机素材目录。未保存的加工内容在手动退出时不会自动保留。
- 「Clear」清空当前加工模块，「重置」保留样本并还原处理参数。

## 第一次使用

1. 把一个或多个文件夹拖到左侧目录区，出现提示后松手即可自动扫描子目录。重复拖入会刷新索引。也可点「全部音效」旁的 ＋。左侧选文件夹，Ctrl+F 按文件名和完整路径做多关键词搜索。F5 重新扫描。右键根目录可移出素材库。
2. ↑ ↓ 切换素材，0–5 评分。再次点同一颗星可取消评分。左下角 1★–5★ 索引显示全库各档数量，单击筛选精确星级，再点一次取消。顶部星级菜单用于筛选最低评分。评分按路径保存在本机。
3. 在左下波形上拖动框选。滚轮以鼠标为中心缩放，拖边界微调，按 Shift 重新框选，右键恢复整段。P / N 根据静音间隔寻找上一个或下一个片段。自动分段仅作起点，嘈杂素材建议手动调整。
4. 按住预览区右上角的「拖出 WAV」拖到 DAW 或加工区。有选区时只拖出选区，否则拖出整段。单击按钮可另存。也可直接拖动选区，按 Enter 或单击空白加工区载入样本。列表行拖出的是完整源文件。
5. 加工区以载入时的样本为独立输入。继续浏览素材不会替换当前模块。拖入新样本会替换模块。按 R 或点「反转」倒放，再按一次恢复。已框选的范围也会镜像到倒放后对应位置。
6. 上下拖动旋钮或滚轮调节，Shift 精调，双击复位。可调音高、时长、低切和高切、共振、元音共振峰、压缩、失真、增益、归一化和目标采样率。「旁通」试听及输出当前模块的输入。加工区再次框选后可直接拖出该段，或点「裁剪」把选区和当前效果固化为模块的新输入。重置会恢复当前输入的参数，无法撤销已固化的裁剪。
7. 按住右侧「拖出 WAV」放到 DAW 时间线，松开后模块仍在原位。单击可另存为新文件。请在关闭软件前保存要保留的加工结果。

## 双切 EQ

点加工区的「双切 EQ」或 EQ 缩略图。低切和高切可单独启用，也可同时使用。拖动青色和橙色节点，或上下拖动频率数值。展开两侧的斜率菜单，分别选择 6、12、24、36、48 dB/oct。频响图横轴是对数频率，纵轴是 dB，反映这两个滤波器的合成响应。点击「旋钮」返回，主界面保留小图。

初始两端关闭。共振旋钮调节两个已开启滤波器的二阶节，6 dB/oct 的一阶滤波器没有共振。默认 Q 下为 Butterworth 响应。图中不包含共振峰和失真等其他处理。

## 播放和选区

- 两边各自有播放、暂停、停止、循环、音量、选区和播放位置。两路共享一个 Windows 输出，采用互斥试听。手动播放一边时另一边暂停并保留位置。加工区正在播放时，浏览文件不会自动抢播。
- 有选区时，播放从选区起点开始，在终点停止。打开该区的「循环」会回到选区起点。没有选区时使用整段。单击选区内可从该位置试听，单击选区外从选区起点开始。播放中修改范围立即更新边界。
- 空格播放或暂停当前区，Esc 停止两区。预览区和加工区的音高旋钮均以音分显示。正中为 0，左端 −1200 为低八度，右端 +1200 为高八度。横向或纵向拖动，滚轮每格 100 音分，按住 Shift 微调 1 音分，双击回中。预览速率范围为 0.25–3×。监听音量默认 −12 dB，最低静音，独立保存，不影响导出。预览音高、速率和加工增益会写入导出。
- 支持单声道和立体声。监听通过系统默认播放设备以 48 kHz 输出。导出为 24 位 PCM WAV，默认保留源采样率。加工区可改为 22.05、44.1、48、88.2、96 或 192 kHz。过大的增益会使输出削波。
- 原始素材按帧解码到内存，每个输入上限为合计 4800 万个采样点。长音频、极端拉伸和多次处理可能有延迟。加工采用后台整段渲染并刷新波形，调节时合并连续变更。共振峰采用三组峰值滤波器模拟 A/E/I/O/U 元音。

## 文件位置

`%LOCALAPPDATA%\CYEKSoundFactory` 中的 library.json 保存目录、偏好和星级，index.json 是可重建的索引。Renders 子目录保存拖放生成的 WAV，包括取消拖动时已生成的文件。**DAW 可能直接引用这些 WAV。** 清理前先把工程媒体复制到工程目录。另存为不会覆盖已有文件。

## 开发与验证

使用 .NET 8 SDK、PowerShell 和 Windows x64。首次构建从 NuGet 还原锁定依赖，从 SoundFile wheel 校验 SHA-256 后提取 libsndfile。依赖和许可见 [THIRD-PARTY.md](THIRD-PARTY.md)。

```powershell
.\Build.ps1
dotnet run
dotnet run --project tests
dotnet run --project tests -- "D:\Audio\Samples"
```

最后一条把示例路径换成含有单声道或立体声音频的测试文件夹。测试使用独立临时设置，包含静音设备播放、选区边界、互斥切换、循环、移调与时长、采样率、立体声反转、WAV 回读和 Windows CF_HDROP。传入目录时还会测试 WPF 界面并输出界面截图。具体 DAW 是否接受拖放需要在宿主内验证。

| 文件 | 职责 |
| --- | --- |
| MainWindow.xaml / App.xaml | 界面布局与控件样式 |
| MainWindow.xaml.cs / Library.cs | 目录扫描、过滤、索引、评分、列表缩略图 |
| Controls.cs | 波形绘制、框选、缩放、旋钮 |
| Workbench.cs | 预览和加工状态、渲染调度、文件拖放 |
| Audio.cs | 解码、片段、自动分段、DSP、WAV 写出 |
| Layout.cs | 全屏与窄窗口布局 |
| Equalizer.cs / EqPanel.cs | 双切滤波器、响应曲线与交互 |
| Monitor.cs | 两个独立播放状态和互斥音频输出 |
| tests/Program.cs | 合成信号和界面回归测试 |

## 交互参考

波形预览与选区沿用 [REAPER Media Explorer 的工作方式](https://dl.reaper.fm/userguide/ReaperUserGuide503.pdf#page=81)，多段素材导航参考 [Soundminer Identify Regions](https://info.soundminer.com/docs/auto-identify)。音高和时长分离参考 [FL Studio Sampler](https://www.image-line.com/fl-studio-learning/fl-studio-online-manual/html/chansettings_sampler.htm)，按需载入与波形反馈参考 [Phase Plant](https://kilohearts.com/docs/phase_plant)。本项目独立实现界面和交互，没有嵌入这些产品的插件或代码。
