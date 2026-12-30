# gpro2-battery-tray

一个只有几百行的 Windows 托盘小工具，用来**实时显示罗技无线鼠标的电量**——不装 Logitech G HUB，也不后台常驻大体积驱动，直接走 HID++ 2.0 协议向 LIGHTSPEED 接收器要数据。

> 非官方项目，与 Logitech 无任何关联。G PRO、LIGHTSPEED 等名称归 Logitech 所有。

![platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-0078D4)
![runtime](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4)
![license](https://img.shields.io/badge/license-MIT-green)

---

## 截图

![托盘右键菜单：设备名 + 电量 + 菜单项](assets/screenshot-tray-menu.png)

*托盘图标本身就是电量条，颜色按电量分档；右键菜单直接显示设备名和精确百分比（图上为 37%，橙色档）。*

## 功能

- **托盘常驻**：图标本身就是电量条，颜色分档：绿（>45%）、橙（21–45%）、红（≤20%）、灰（设备休眠/读不到）
- **悬停看数值**：`G PRO 2 LIGHTSPEED · 47% · 使用中`
- **自动刷新**：每 60 秒一次；系统从睡眠/休眠恢复时立刻重读（监听 `PowerModeChanged`）
- **低电提醒**：≤20% 时弹一次气泡
- **开机自启**：右键菜单一键开关，写当前用户 `Run` 键，不需要管理员权限
- **零依赖**：只用 `hid.dll` / `setupapi.dll`，单 exe，无配置文件、无网络请求

## 兼容性

| 项目 | 说明 |
| --- | --- |
| 系统 | Windows 10 / 11（x64） |
| 运行时 | .NET Framework 4.8（Win10 1903 起系统自带） |
| 设备 | 罗技 LIGHTSPEED 接收器（USB VID `046D`）下的无线鼠标 |
| 已验证 | G PRO 2 LIGHTSPEED，Windows 11，单接收器单设备 |
| 未验证 | 多设备共用一个接收器、Unifying 接收器、蓝牙直连模式 |

理论上任何支持 HID++ 2.0 `UNIFIED_BATTERY (0x1004)` 特性的罗技设备都能读；不支持该特性的会显示"设备无响应"。

## 安装

1. 从 [Releases](../../releases) 下载 `GProBatteryTray.exe`
2. 双击运行，托盘出现电池图标即成功
3. 需要开机常驻：右键图标 → 勾选「开机自动启动」

首次运行若图标被折叠进托盘溢出区（`^`），把它拖到可见区域即可，之后 Windows 会记住位置。

## 使用

| 操作 | 效果 |
| --- | --- |
| 鼠标悬停 | 查看设备名 + 精确百分比 + 状态 |
| 双击图标 | 立即重新读取 |
| 右键 → 立即刷新 | 同双击 |
| 右键 → 开机自动启动 | 增删 `HKCU\...\Run` 项 |
| 右键 → 退出 | 结束进程并移除托盘图标 |

## 构建

### 方式一：用系统自带的 csc（无需装 SDK）

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

产物在 `bin\Release\GProBatteryTray.exe`。仅需 .NET Framework 4.8 自带的 `csc.exe`。

### 方式二：dotnet / MSBuild

```powershell
dotnet build .\GProBatteryTray.csproj -c Release
```

### CI

`.github/workflows/build.yml` 在 `windows-latest` 上跑 `dotnet build`，产物作为 artifact 上传。打 tag（如 `v1.0.0`）会附带触发构建。

## 工作原理

1. 枚举 HID 接口，挑出罗技（`VID_046D`）、Usage Page 为 `0xFF00`、输出报文长度 ≥ 20 的集合——这是 HID++ 2.0 的长报文通道（report ID `0x11`，20 字节）。
2. 向接收器的设备槽位 `1..6` 逐个发 `IRoot.getFeature(0x1004)`，返回非零特性索引即表示该槽位有支持统一电池特性的设备。
3. 调 `UNIFIED_BATTERY.getStatus()`，取回 `soc` / 电量档位 / 充电状态 / 外部供电状态。

实测经验：这类接收器的**短报文通道（report ID `0x10`）会吞掉请求**，必须走 20 字节长报文才能拿到应答；这也是同类小工具常见的坑。

## 已知限制

- 鼠标关机或深度休眠时读不到数值，图标转灰——这是设备侧不回应，不是软件问题
- 只处理 LIGHTSPEED 接收器，蓝牙直连模式不在范围内
- 设备名取自接收器的 Product String，可能显示为接收器型号而非鼠标型号
- 托盘图标尺寸固定 32×32，Windows 会自行缩放到 16×16

## 隐私

纯本地运行，不联网、不采集、不上报任何数据。

## 反馈

读不到电量、装不上、想加别的设备支持，请到 [Issues](../../issues) 提，附上鼠标型号、接收器信息（设备管理器里看 `VID_046D` 下的硬件 ID）和系统版本。

## 许可

[MIT](LICENSE)
