# MouseKeyMapper

一款极简、超轻量的 Windows 原生鼠标按键映射工具（单个 ~42 KB 的 `.exe`，无需安装任何运行库或第三方驱动）。

最初为**用鼠标侧键触发语音输入（如按住双侧键映射为 `Right Ctrl`）**而设计，现在支持最多 **5 组自由自定义映射**，点击格子直接按鼠标/键盘即可录入，改完即刻生效。

A minimalist, ultra-lightweight native Windows mouse-to-keyboard remapper (~42 KB standalone `.exe`, zero external dependencies). Supports up to 5 custom rules with direct press-to-record for single buttons and 2-button chords (e.g. holding both mouse side buttons to push-to-talk with `Right Ctrl`).

---

## 核心特性 / Features

- **极简 5 行映射列表**：每行一条规则（`启用` + `鼠标按键` → `键盘按键` + `按住/点击` + `清空`），自动保存，无需繁琐配置。
- **直接按键录入（支持四种手势）**：
  - **鼠标侧**：
    - **单按**：前侧键、后侧键、中键、右键、滚轮上/下
    - **双击**：连按两下即可录成 `前侧键 ×2`、`后侧键 ×2` 等
    - **长按**：按住不放 ≥ 0.5 秒自动按 `0.5s / 1s / 1.5s / 2s` 递增录制（如 `长按 前侧键 (1s)`），短按仍保留原功能零冲突
    - **双键组合**：同时按住两个鼠标键后松手（如 `后侧键 + 前侧键`、`右键 + 左键`）
  - **键盘侧**：支持任意单键或组合键，精确区分左右 `Ctrl` / `Alt` / `Shift` / `Win`。
- **智能不误触**：
  - 组合键 / 双击 / 长按可同时共存于同一个侧键上（例如：`后侧键 + 前侧键` 按住说话、`前侧键 ×2` 回车、`长按 后侧键 (1s)` 触发另一个快捷键，而短按单侧键依然保留浏览器前进/后退）。
  - 单独点按侧键时自动补发原生点击，浏览器的前进/后退、中键关标签页全部原样保留。
  - 按住模式下，双键组合需**全部松开才释放**，避免语音输入中途大拇指轻微松动导致断录。
- **不抢焦点的悬浮提示胶囊**：触发时在屏幕底部显示状态条（`WS_EX_NOACTIVATE | WS_EX_TRANSPARENT`），不会打断当前输入框光标，可随时关闭。
- **极简常驻托盘**：支持开机自启、暂停/启用、一键打开所在目录，兼容蓝牙 / 2.4G / 星闪 / 有线各类鼠标。

---

## 快速使用 / Quick Start

1. 前往 [Releases](../../releases) 下载最新版的 `MouseKeyMapper.exe`（免安装，直接双击运行）。
2. 默认内置 **映射 1**：`后侧键 + 前侧键` → `Right Ctrl`（按住模式）。
3. **双击右下角蓝色托盘图标**（或右键 → `映射设置...`）打开设置界面：
   - 点击左边格子 → 直接按下鼠标按键（或同时按住两个键后松手）完成录入。
   - 点击右边格子 → 直接按下键盘按键或组合键完成录入。
   - 按 `Esc` 可随时取消录制。
4. 配置文件会自动保存在程序同目录的 `settings.ini` 中。

> **权限说明**：如果目标软件（如某些语音输入工具或游戏）是以**管理员身份**运行的，请同样右键以管理员身份运行 `MouseKeyMapper.exe`，以便 Windows 允许模拟按键传递到高权限窗口。

---

## 本地编译 / Build from Source

无需安装 Visual Studio 或 .NET SDK，直接使用 Windows 自带的 .NET Framework 4.x 编译器即可一键编译：

```bat
build.bat
```

编译完成后会在当前目录生成 `MouseKeyMapper.exe`。

### 文件结构

| 文件 | 说明 |
| --- | --- |
| `SideButtonsToRCtrl.cs` | 程序入口、单实例控制、托盘图标与菜单、开机自启 |
| `SettingsForm.cs` | 极简 5 行映射设置界面、鼠标与键盘直录 Hook |
| `InputEngine.cs` | 全局低级鼠标钩子（`WH_MOUSE_LL`）与多规则按键映射引擎（`SendInput`） |
| `Config.cs` | 规则数据结构、`settings.ini` 读写与键名格式化 |
| `OverlayForm.cs` | 屏幕底部无焦点穿透悬浮状态提示条 |
| `build.bat` | 一键编译脚本 |

---

## License

[MIT License](./LICENSE)
