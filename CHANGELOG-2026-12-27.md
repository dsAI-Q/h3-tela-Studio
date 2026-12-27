# tela-Studio 0.8.1 更新说明（2026-12-27）

## 修复

- 所有生成页新增「反向提示词…」入口（参数区 CFG 右侧，点开弹窗填写/清空），解决 CFG > 1 生图报
  `--cfg > 1.0 requires a non-empty --prompt-neg` 的问题。
- 反向提示词留空时不再拦生成：CFG > 1 时由程序自动补默认反向词
  `blurry, deformed, low quality, jitter, artifacts` 并在日志写明；用户填了就用用户填的。
  任何 CFG 下都不会因为没填反向提示词而中断生成。
- 反向提示词随生成记录、队列快照、预设一起保存和复用；MCP 接口在 CFG > 1 时也自动补默认反向词。
- 原「有重影 → 用质量档」提示移到质量档下拉的悬停提示，把位置让给反向提示词按钮。

## 验证

- 完整权限 `--selftest`：**406 项通过，0 失败**（含 MCP 组）。
- 真实生图：CFG=3.0、反向提示词留空，走 `/v1` 生图成功（196,271 字节）。
- 1920×1080、1600×900、1366×768、1280×720、1120×720 五档窗口截图通过，按钮不压盖、不裁切。

## 安装

- 直接运行 `tela-Studio.exe`（单文件，需要 .NET Framework 4.x），或使用 `tela-Studio-portable.zip`（exe + README）
- 模型网盘：https://pan.quark.cn/s/1250cdf308df ；目录结构见 README
- 引擎要求：tela ≥ 0.5.20；cu128（CUDA 12.8+/R570+）或 cu134（CUDA 13.0+/R580+）

**tela-Studio.exe 836608 字节，SHA256 `47EEE8B48B68FF4C4B4842EA6A640C329DF70DCE08623CB562D89907199E466B`**
**tela-Studio-portable.zip 530245 字节，SHA256 `17ECDCE108B7D2617730C6613E7042DB408D75B8E8D65A19197E6480F8C2B3E9`**
