# MicBridge

Windows 实时人声音频工作台。使用 WO Mic 或配套 iPhone 发送端作为输入，通过 VB-CABLE 将处理后的声音交给录音、会议或直播软件。

## Windows 快速开始

1. 从 [Releases](https://github.com/ZhangShiQi/MicBridge/releases/latest) 下载 Windows ZIP，解压到固定文件夹，运行 MicBridge.exe。请保留旁边的 vendor 文件夹。需要 Windows 10/11 和 .NET Framework 4.8。
2. 在「设备与输出」点击「安装 VB-CABLE」，确认 Windows 的管理员权限提示。安装程序会使用包内的官方驱动；按厂商说明重启 Windows，然后刷新设备。已有可用驱动时会显示「VB-CABLE 已就绪」。
3. 在左侧「输入」选择录音设备。使用 WO Mic 时，先在 [WO Mic](https://wolicheng.com/womic/) 客户端连接手机。也可以选择「iPhone · Wi-Fi 直连」，使用本仓库的 [iOS 发送端](ios/README.md)。
4. 「输出」默认选中 CABLE Input，也可选择耳机等播放设备。停止处理后可以切换设备。使用 CABLE Input 时，点击「开始处理」，在录音或会议软件中选择 **CABLE Output**。需要监听时勾选「侦听此设备」。

效果链支持低切、底噪抑制、压缩、增益、限幅、逐层旁路和预设。可按需展开实时频谱，切换输入与输出对比曲线或经典柱状图。最小化后在托盘运行。打开「登录时自动启动」可在下次登录时恢复上次使用的已保存预设。

## VB-CABLE

基础版 VB-CABLE 由 **VB-Audio** 提供。它是 donationware，欢迎捐助或购买许可证。驱动按官方原包分发，其权利属于原作者。企业、机构等部署请查阅厂商许可条款。 [官网与捐助](https://www.vb-cable.com/) · [授权与分发条款](https://vb-audio.com/Services/licensing.htm)

## 从源码构建

在安装 .NET Framework 4.8 Developer Pack 的 Windows 上，用 Visual Studio 打开 windows/MicBridge.csproj，或在 Developer PowerShell 中运行：

    msbuild windows/MicBridge.csproj /p:Configuration=Release

输出目录为 windows/bin/Release。运行 MicBridge.exe --check 执行音频处理自检。iPhone 端需要在 Mac 上用 Xcode 编译，并通过自己的 Apple 开发团队签名。

## Windows 自动更新

从 1.1.0 起，MicBridge 启动后及每六小时检查 GitHub Releases 的最新正式版。新版下载到原程序旁边的 .micbridge-updates 暂存目录，并校验 SHA-256、版本和音频自检结果。从 Windows 1.6.5 起，重启更新或下次启动时会先替换原安装目录中的程序，再从原路径运行。指向该路径的快捷方式和登录自启动项继续有效。启动时会清理已安装的旧版本包。请保留原目录并放在当前用户可写的位置。更新无需重新安装驱动。录音途中可以继续工作，也可在停止处理、保存预设后点击「重启更新」。网络失败时，后台会在约 30 分钟后重试。

1.0.0 用户需手动下载一次新版。若自启动已指向旧目录，请在新版中重新启用登录自启动。

## 变声效果

在效果链下拉框选中效果后点「添加」。机器人音通过载波调制产生金属声；音高变换支持 −12 至 +12 半音和干湿混合；音色塑形分别调节厚度和明亮度。试做明亮声线时可从 +3 半音、明亮度 +2 dB 开始；浑厚声线可从 −3 半音、厚度 +3 dB 开始。默认人声预设保持原有设置。
