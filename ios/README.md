# MicBridge iPhone 发送端

支持 iOS 16 及以上。用 Mac 解压工程，在 Xcode 打开 MicBridgePhone.xcodeproj，选择 MicBridgePhone target。在 Signing & Capabilities 选择自己的 Team，将 Bundle Identifier 换成自己的唯一标识。连接自己的 iPhone，选它作为运行目标，按 Run。按手机提示开启开发者模式。

## 在 Mac 终端安装到 iPhone

使用 Xcode 16.2 和 iOS 18 时，将 `install-iphone.sh` 放在已经配置好 Team 和 Bundle Identifier 的 `MicBridgePhone.xcodeproj` 旁边。连接并解锁 iPhone，在这个目录的终端运行：

```bash
bash install-iphone.sh
```

脚本会选择唯一可用的 iPhone，使用现有签名设置编译、安装并启动 App。有多台手机时，运行 `bash install-iphone.sh "你的 iPhone 名称"` 指定名称，或传入设备 UDID。

## 首次连接

1. 在 Windows 启动 MicBridge.exe，输入来源选「iPhone · Wi-Fi 直连」，点「开始处理」。保留原来的 VB-CABLE 安装。系统若询问防火墙访问，仅允许可信专用网络。
2. 手机和电脑连到同一个可信局域网。手机填电脑面板显示的 IPv4；如果电脑列出多个地址，选与手机在同一局域网的网卡。电脑可以通过网线连接同一路由器。
3. 在手机前台点「开始传音」，允许麦克风和本地网络访问。确认电脑显示「iPhone 已连接」且频谱随说话变化，再按侧边键锁屏。
4. 在 Windows 录音机选择 CABLE Output。可录一分钟，在锁屏前后分别说话，并在锁屏一分钟后再说一句检查持续性。

## 行为

传输使用 TCP 48620。发送端先发送 ASCII MBR1，然后连续发送 48 kHz、16 位小端单声道 PCM。接收端每 960 个采样送入现有效果链。协议面向可信局域网，未加密、无身份验证；接收模式停止时关闭监听端口。

手机录音会话声明后台 audio 模式，正常锁屏期间继续采集。Wi-Fi 连接失败时自动重试；通话等系统音频中断会停止采集，需要回到前台重新开始。手动强制退出也会停止采集。

Windows 已通过分段 TCP 数据接收、PCM 样本一致性、断线重连和增益处理测试。iOS 工程需要在 Mac 上编译签名，并在实际设备上验证锁屏和网络表现。

