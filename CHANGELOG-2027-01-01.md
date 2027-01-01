# tela-Studio 0.9.0 更新说明（2027-01-01）

## 新增

- **MAGI-2 生视频页**（左侧导航第 4 项）：独立调用多量化版 `tela.exe`，支持文生视频 T2V、图生视频（首帧）和参考图生成 R2V（参考图 1–4 张、参考视频 1 段、参考音频 1 段；参考音频用 `audio_ref.py` 自动编码）。图生视频 / 参考生成会自动生成 `wan.tmap`。队列、生成记录、素材库和「复用参数 / 再来一次」全部接通。
- **分辨率 / 画幅**：5 档分辨率（360p / 480p / 540p / 720p / 1080p）× 15 种画幅 + 自定义；宽高可直接改（32–4096，自动对齐 16 的倍数）。
- **模型多选**：主模型下拉（`diffusion_models` 下的分片目录 / 单文件）；文本编码器下拉（BF16 分片、单 safetensors、GGUF）。已实测 `MAGI-2-QTIP 2-bit` + `Qwen3.5-27B-Q4_K_M.gguf`：640×352、13 帧、6 步，文生 769.2 秒、图生 765.4 秒。
- **显存 / 内存自动预算**：`0=自动` 按当时空闲显存算（总显存 /16，限 768–2048 MiB，开动态预览再 +512 MiB；不足 1 GiB 拒绝启动），并设 `TELA_MAGI2_AUTO_RESERVE_MIB` 让引擎在编码后重读显存、重排权重；内存按工作台公式，≥120 GiB 内存机有高档。手填 >0 覆盖自动。
- **动态预览**：MAGI-2 页新增「动态预览」（默认开）。6 步在第 2/4/6 步更新，5fps 循环，显示「第 N 步 · 仅供预览」；只走内存，解码失败不影响出片。
- **长视频放大自动分块**：放大页新增「长视频自动分块（防爆显存）」（默认开，每段默认 5 秒）；ffmpeg 无损切段 → 逐段放大 → 拼回，直接拼接失败自动重编码。
- **队列**：新增「每条结束后释放显存（/free，下一条重新加载权重）」（默认开）；失败后停 serve，下一条重新拉起。

## 修复

- MAGI-2 图生视频用 `--ref`（多量化版不认 `--first-frame`）；`--video-vae` 要传 `wan.tmap` 并设 `TELA_STUDIO_WAN` / `TELA_CACHE`（都已自动处理）。
- `tela.exe` 带 Low 完整性标签会导致采样完 `cannot create output file`：修环境标签为 Medium（`tela.exe` 和 `bin` 整目录）。
- 队列 / 历史重跑、MAGI-2 结束后开始按钮恢复、素材库再次生成、生成记录复用参数。
- 放大分块用的 ffmpeg 调用改为事件读 stderr，取消/900 秒超时能真正 Kill，不再卡死。

## 验证

- 完整权限 `--selftest`：**404 项通过，0 失败**（本机 HTTP.sys 权限下 McpServer 组 SKIP）。
- 1920×1080、1120×720 截图通过（`--late-tab magi2` 真实流程），标题 / 导航 / 左下角均显示 0.9.0 和适配 tela 0.5.26。
- Q2 + Q4_K_M 真机：T2V 769.2 秒、I2V 765.4 秒；1 步动态预览 148.2 秒、收到 448×246×4 turbo 预览帧。
- Q2/Q4 文件校验：Q2 44 文件 125.52 GiB；Q4_K_M 16,740,812,704 B，SHA256 与 HF 一致。

## 安装

- 直接运行 `tela-Studio.exe`（单文件，需要 .NET Framework 4.x），或使用 `tela-Studio-portable.zip`（exe + README）
- 模型网盘：https://pan.quark.cn/s/1250cdf308df ；目录结构见 README
- 引擎要求：tela ≥ 0.5.26；cu128（CUDA 12.8+/R570+）或 cu134（CUDA 13.0+/R580+）
- MAGI-2 另有独立的多量化版 tela.exe（0.6.3），不能和 H3 引擎互换

**tela-Studio.exe 915968 字节，SHA256 `DE2E0BE7806416F7F144CD985405FA84F2F8A53E87F7DD0B12BDB1FA8FD9FDD0`**
**tela-Studio-portable.zip 563633 字节，SHA256 `3795054A9A6E8CE5BF4001E6C0F940643E7594B39BB23FC1F0ED576CA8E4443D`**
