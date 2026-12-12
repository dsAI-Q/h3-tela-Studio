# 大圣Ai · tela-Studio

把 [sfumato-ai/tela](https://github.com/sfumato-ai/tela)（MiniMax-H3 的 C++20/CUDA 裸机推理引擎）封装成 Windows 桌面工具。
不用敲命令，在窗口里填提示词、丢参考图，点一下就出带声音的视频。

![主界面](screenshots/main.png)

![日志框里的品牌名片](screenshots/adcard.png)

## 版本对照（装错版本先看这里）

| tela-Studio | 适配的 tela 引擎 | CUDA / 驱动 | 说明 |
|---|---|---|---|
| **v0.5.2（当前）** | **tela ≥ 0.5.20** | **cu128：CUDA 12.8+/R570+**；**cu134：CUDA 13.0+/R580+** | 彩色流体背景（鼠标跟随）+ 圆角磨砂玻璃卡片/按钮；默认 1920×1080，拖边框等比缩放 |
| v0.5.1 | tela ≥ 0.5.20 | 同上 | 深色界面 + 单色飘烟 |
| v0.5.0 | tela ≥ 0.5.20 | 同上 | 左侧导航 + 右侧推荐位；放大 / ControlNet / 省内存 |
| v0.4.7 | tela 0.4.24 ~ 0.5.19（cu128） | CUDA 12.8+/R570+ | 基础出片、分镜、局部重绘、Viggle。**0.5.20 的 cu134 包会误报缺 DLL** |
| v0.4.0 及更早 | tela 0.4.x | CUDA 12.8/R570+ | 老界面 |

引擎的 cu128 / cu134 两种包由驱动决定：`nvidia-smi` 右上角 CUDA Version ≥ 13.0 装 cu134（476 MB，带 L2 缓存优化），否则装 cu128（600 MB）。
界面标题下方和左下角都会显示**当前引擎实际版本 + cu 分支**，对不上时按上表换包即可。

## v0.5.2 新增（视觉）

- **彩色流体背景**：紫/青/洋红/青绿/橙五种颜色的烟团缓慢漂移；鼠标移动时在指针处补充高饱和色团，跟随手感接近 blog 的 WebGL 流体。
- **圆角磨砂玻璃**：页签、参数区、导航、推荐位都用圆角卡片（背后是 1/14 缩放的模糊底图 + 半透明深色 + 细亮边）；按钮改成圆角胶囊，四角不会再露出黑方块。
- **去除硬边框**：输入框/下拉/列表改成无边框 + 柔和玻璃色；提示文字和尺寸提示提亮。
- 流体约 5 帧/秒，占单核一半以内；左下角「背景飘烟」仍可关。

## v0.5.1 新增（界面）

- **深色主题 + 飘烟背景**：参考 <https://dashengai.pages.dev> 的流体背景，用 GDI+ 低分辨率烟雾层实现（约 4~5 帧/秒，每帧只算几个烟团）。
  左下角「背景飘烟」可开关，状态存在 `data\ui.cfg`。
- **默认窗口 1920×1080**，可拖四边/四角调整大小；界面控件按比例等比缩放（含字体），最小 1100×680。

## v0.5.0 新增

- **界面**：页签目录移到左侧导航，中间操作区，右侧「UP推荐」圆形按钮广告位（点击用默认浏览器打开）。
- **放大页**：RelayVSR 2×/4×、SeedVR2 / SeedVR2-7B，独立放大现成视频或图片（不用先渲染）。
- **控制页**：ControlNet-Union v2（姿态/深度/边缘），模型可复用 ComfyUI 的 `models/controlnet`。
- **高级页**：`--plato-key` 小编码器（25.6 GB 32B → 2B/4B/8B）、`--gpu-limit` GPU 占用上限、`--swiglu-quant off`、
  `--spark-reblock-reuse`、`--step-cache tea/reuse/taylor`、参考图 `:match/:max/:prompt`、锁定帧 pins、音频窗口、yuv444p、命名模板。
- **下载**：自动按驱动选 cu128 / cu134；新增「只下 ControlNet-Union（6.3 GB）」。
- **环境检测**：不再硬编码 `h3.dll` / `_12` 的 DLL，cu134 和 0.5.20 改名后不会误报；版本提示按上表口径。
- 参考视频/音频上限 3 → 16 段。

## 为什么用 tela（和 ncnn 版比）

| | h3-ncnn-Studio（ncnn 后端） | **tela-Studio（tela 后端）** |
|---|---|---|
| 权重 | 191.9 GB（BF16） | **11 GB（INT4，三个模式各一）** |
| 加载时间 | 90~125 秒 | **6~7 秒** |
| 显存 | 12~16 GB | **6 GB 起**（16 GB 卡全量常驻） |
| 文本编码 | 每次重算 | **常驻服务 + KV 前缀缓存，第二次 0 秒** |
| 推理 | Vulkan（ncnn） | CUDA/PTX 自研 kernel |

实测（RTX 5070 Ti，48 GB 内存）：

| 场景 | 耗时 |
|---|---|
| 832×480 / 48 帧 / 5 步，**首次**（含 16.9 秒文本编码） | 28 秒 |
| 同上，**第二次**（KV 缓存命中，编码 0.0 秒） | **10 秒** |
| 736×1312 / 73 帧 / 5 步 | 79 秒 |

**本工具的核心设计就是围绕这个缓存做的**：界面常驻一个 `tela serve`，同一提示词第二次生成从 28 秒压到 10 秒。

## 快速开始

1. **下载 tela**：从 [tela Releases](https://github.com/sfumato-ai/tela/releases) 拿最新版。**cu128 用 `tela-windows-x86_64-cu128.zip`，cu134 用 `tela-windows-x86_64-cu134.zip`**（工具里的「下载…」会自动按你的驱动选），解压到任意英文目录（例如 `E:\h3-tela\tela`）。
2. **准备模型**（约 34 GB，三个模式都下才完整）：

```
E:\h3-tela\models\
├─ diffusion_models\
│   ├─ minimax-h3-ref2va-int4.safetensors     11.77 GB  Ref2VA
│   ├─ minimax-h3-fl2va-int4.safetensors      11.78 GB  FL2VA
│   └─ minimax-h3-image-int4.safetensors      11.79 GB  静帧
├─ text_encoders\
│   └─ qwen3vl_32b_minimax_h3_int8_convrot.safetensors  25.28 GB
├─ vae\
│   ├─ minimax_h3_video_vae_int8_convrot.safetensors
│   ├─ minimax_h3_audio_vae_fp32.safetensors
│   └─ minimax_h3_image_vae_fp16.safetensors
└─ loras\                                       可选
```

INT4 权重来自 [`sfumato-ai/MiniMax-H3-INT4`](https://huggingface.co/sfumato-ai/MiniMax-H3-INT4)，
文本编码器和 VAE 来自 `Comfy-Org/MiniMax-H3`。**如果你已经装了 ComfyUI，可以直接把这两个目录用
目录联接（junction）指过去，省 30 GB 下载**：

```bat
mklink /J "E:\h3-tela\models\text_encoders" "E:\ComfyUI\...\models\text_encoders"
mklink /J "E:\h3-tela\models\vae" "E:\ComfyUI\...\models\vae"
```

3. **运行 `tela-Studio.exe`**，顶部「tela 程序」选到 `tela.exe`，模型目录选到 `models`。
4. 填提示词、丢参考图，点「开始生成」。

## 三种模式

| 页签 | tela checkpoint | 说明 |
|---|---|---|
| 多模态参考 Ref2VA | `minimax-h3-ref2va-int4` | 最多 **9 张参考图** + **16 段参考视频** + **16 段参考音频** |
| 首尾帧 FL2VA | `minimax-h3-fl2va-int4` | 首帧必填；尾帧可空（空了自由收尾） |
| **AI 生图** | `minimax-h3-image-int4` 或 `ref2va` | 文生图（只给提示词）/ 图像编辑（给参考图 + 提示词） |

切换模式时工具会**自动重启对应的 tela serve**（一个 serve 只服务一个 checkpoint）。

**参数会跟着模式变**：AI 生图页没有「时长」参数（静帧没有帧数概念），
Ref2VA 和 FL2VA 各有自己的宽高比复选框。

### 一键下载

底部「下载…」按钮：

- **① 下载 tela 程序**（约 595 MB）：从 GitHub 下 `tela-windows-x86_64.zip`，解压到安装目录\tela
  - 地址是 `/releases/latest/download/…`，**每次点都是官方的最新正式版**（预发布版不算）
  - 已经装过就不会自动再下；想升级就再点一次 ①，会覆盖旧目录
  - 下完会打一行版本，例如 `完成：…\tela\bin\tela.exe　（sfumato tela 0.4.27 (abi v2)）`
- **② 下载模型**（约 36 GB）：三个 INT4 checkpoint + 2D Image VAE，自动断点续传

装好之后整个目录拷到别的电脑就能用，不用再配环境。

### 环境检测（换电脑第一件事）

底部「环境检测」按钮会把整条链路查一遍，**18 项**逐条给结论：

```
[正常] tela 程序：E:\h3-tela\tela\bin\tela.exe
[正常] tela 运行文件：tela.dll / h3.dll / cudart / cublasLt 齐全
[正常] tela 自检：doctor 正常（abi v2）
[正常] tela 版本：0.4.27（/v1 接口：真进度条、参考缓存可用）
[正常] 显卡 / 驱动：RTX 5070 Ti（sm_120）　驱动 CUDA 13.4　运行时 CUDA 12.8
[正常] CUDA 运行时：tela 包自带 12.8，不用装 CUDA Toolkit
[正常] 显存：共 15 GB，当前空闲 14 GB
[正常] VC++ 运行库：vcruntime140 / msvcp140 已装
[正常] ffmpeg：tools\ffmpeg\bin\ffmpeg.exe
[正常] 内存：共 47 GB
[正常] 模型：主权重：找到 3 个 checkpoint
[正常] 模型：文本编码器 / 视频 VAE / 音频 VAE / 2D 图片 VAE
[正常] 磁盘空间：剩 381 GB
[正常] 输出目录：可写
[正常] 路径：纯英文路径
```

依据是 tela 官方的 `tela doctor --json`（不看它的说法，直接读它报的字段），
再加上 tela 不会报告的项：VC++ 运行库、ffmpeg、磁盘空间、输出目录、中文路径。

![环境检测](screenshots/env_dialog.png)

**缺什么点「一键安装缺失项」**：

| 缺的 | 怎么补 |
|---|---|
| ffmpeg | 自动下免安装版到 `tools\ffmpeg\bin`（GitHub / gyan 两个源，慢的那个自动跳过），并自动加到 `tela serve` 的 PATH，不用改系统环境变量 |
| VC++ 运行库 | 自动下 vc_redist 静默装（**会弹一次 UAC，点「是」**） |
| tela 程序 / 模型 | 打开「下载…」窗口，你点 ①②（36 GB 不会偷偷开始下） |
| 显卡驱动 | 打开 NVIDIA 驱动下载页（驱动没法静默装） |
| 中文路径 / 磁盘不足 / 老显卡 | 只能人工处理，界面直接把原因写出来 |

**几个故意这么做的设计**：

- tela 起不来时**不瞎猜**：程序会退回 WMI 查显卡型号和驱动版本，只报事实（「检测到 RTX 3060，驱动 31.0.15.3699」），
  不会张口就说「驱动太旧」。
- 缺 **2D 图片 VAE** 会单独列一项：AI 生图缺它会掉回 3D 视频 VAE 并报 400，这是最常见的静帧失败原因。
- 点「开始生成」时会**预检**：缺关键项先弹窗列清楚，让你选「去装 / 照样跑 / 取消」，不静默失败也不硬拦。

命令行版（排查问题、贴给别人看）：

```bat
tela-Studio.exe --env                 :: 打印 18 项检测报告，有缺失返回码 1
tela-Studio.exe --env-fix             :: 把能自动装的（ffmpeg/VC++）装掉，再复检
tela-Studio.exe --env --tela "E:\tela\bin\tela.exe" --models "E:\h3-tela\models"
```

### 多模态参考怎么用

**不选任何参考 = 文生视频（T2VA）**：只写提示词直接开跑，工具就不会带 `refs`，
tela 按文生视频处理（实测 832×480 / 22 帧 / 5 步 lcm，约 32 秒出片）。
下方的提示行会直接写「不选参考就是文生视频（T2VA）」。

Ref2VA 页有三列列表，拖文件进去会自动按扩展名分流：

| 列表 | 上限 | 提示词里怎么指代 |
|---|---|---|
| 参考图 | 9 张 | `<Picture 1>` … `<Picture 9>` |
| 参考视频 | 16 段 | `<Video 1>` … `<Video 16>`（自带音频轨会被一起用上） |
| 参考音频 | 16 段 | `<Audio 1>` … `<Audio 16>` |

参考视频就是「按这段视频的动作/镜头改」——给一张人物图 + 一段视频，
提示词写「把 `<Video 1>` 里的人换成 `<Picture 1>` 里的女子，保持动作和镜头」，
出来就是换脸换人但动作照搬。

**提示**：Ref2VA 用一句话提示词容易变成「原样复制视频」，官方建议写六段式
（subject_definitions / summary / retention_analysis / detailed_description /
overall_soundscape / non_diegetic_music），代码里有参考链接。

## 内核版本与接口（v0.2.3）

tela 内核更新很快（一天能发好几个版本）。工具会自动适配，不用你管：

| 你装的 tela | 走哪个接口 | 你会看到 |
|---|---|---|
| **0.4.24 及以上**（建议） | `/v1/videos` + `/v1/images/generations` | **真进度条**（0→100%）、实时耗时、参考缓存可用 |
| 0.4.11 ~ 0.4.23 | 老的 `/render` | 跑马灯进度条（没有百分比），其余功能照旧 |

启动时读 `/health` 的 `version` 判断；`/v1` 一旦返回 404 会自动退回 `/render`，
**装老内核不会炸，只是没有进度条**。头部会显示当前内核版本，例如「程序就绪　tela 0.4.27」。

### 真进度条

v0.4.24 起 tela 的 `/v1/videos` 是异步任务：提交后轮询 `/v1/videos/{id}` 拿 `progress`，
进度条是真的百分比，旁边显示已用时间。跑完从 `/v1/videos/{id}/content` 把 mp4 拿回来存到你指定的路径
（以前是 tela 自己写，现在工具自己下，所以**输出文件名和「绝不覆盖」规则仍然生效**）。

![生成中的真实进度](screenshots/v023_progress.png)

### 参考缓存（`--ref-cache`，DnA）

参数区第五行「参考缓存」：`关闭` / `auto` / `dna` / `dna:0,3`。
同一批参考图连续出片时省掉重复的参考编码（第一次略慢，之后快）。需要 tela 0.4.24+。

### 顺带修掉的两个真 bug

1. **「显存预算」框以前填了没生效**——请求体里根本没这个字段，现在真发 `vram_budget`。
2. **时长对不上**：tela 的视频帧数只认 `17k+5`（22/39/56/73/124/141…），
   以前按 24fps 硬算，填 1 秒实际出 1.63 秒。现在输入时自动对齐并显示真实时长（橙色字），
   日志里也会写一行「时长 3.00 秒 → 对齐成 73 帧（3.04 秒）」。

## 创作者功能（v0.3.0）

tela 0.4.25 新加的四个功能都接进来了。前三个走 HTTP 的引擎参数（不丢 KV 缓存），
分镜由工具自己编排（tela 的 `--shots` 只在命令行侧，HTTP 没有这个键）。

### 局部重绘（第 5 个页签，v0.4.2 起暂时隐藏）

> 你反馈「局部重绘不好用」，所以这一页先从界面上拿掉了。代码和功能都还在，
> 只是页签不显示；想恢复的话把 `MainForm.InpaintTabVisible` 改回 `true` 重新编译即可。
> 下面是原来的说明，留着备查。

![局部重绘](screenshots/v030_inpaint.png)

1. 选**底图**（要改的那张图，拖进去也行）
2. 点「**框选生成…**」→ 在图上拖一个框 → 框里的白区就是要重绘的区域
   （也能反选、设边缘羽化；或者用「已有蒙版」直接给一张黑白图）
3. 填提示词（描述重绘后应该长什么样）+ 重绘强度（0.4 微调 / 0.6 常规 / 0.9 大改）
4. 想要人脸更清楚就勾「**人脸修复**」——它会把蒙版区域裁出来放大重绘再贴回
5. 勾「差分扩散」能让边缘更稳，但慢一点

**注意**：人脸修复也必须有蒙版（tela 的限制：`--facefix requires --mask`）。
背景默认保留（官方实测未选中区域 58 dB），所以适合换衣服、换脸、去水印、改招牌文字。

实测：832×480 底图 + 400×240 蒙版 + 6 步，一步到位约 26~36 秒。

**尺寸不用选**：局部重绘没有"宽高比"概念——出来就是**底图的尺寸**（宽高各自向下对齐 32），
参数区那一行会直接显示「= 按底图 1344 × 736」，选大底图时还会提醒重绘会慢。
以前这一行保留着「宽高比 / 百万像素」，容易让人以为要另选一个，现在已经隐藏。

**加帽子 / 发饰这类「凭空加物体」**（实测踩过的坑）：

- 框要**往头顶上方多留一圈**（至少留一个帽子高度的空间），否则模型没地方画，
  只会把头发补厚一层
- 重绘强度 **0.85**（0.4~0.6 改不出新物体），勾上**差分扩散**
- 质量档选**高质量**（euler 20~24 步）；lcm 5 步基本出不来
- 蒙版边缘留一点**羽化 8~12**，接缝更淡

**这一页的默认值已经按「加物体」调好**（v0.4.0 起）：切到局部重绘页会自动变成
重绘强度 **0.85**、质量档**高质量**（euler 20 步 + CFG 3）、勾上**差分扩散**，
框选窗口的羽化默认 **8**。切回视频页时采样器 / 步数 / CFG / CRF 会还原成你原来的值，
两页互不影响；在这一页自己改过的值也会记住，下次进来还用你的。

实测：1664×1728 底图、框住头顶到眉毛、0.85 强度 / 24 步 / 差分扩散，**38 秒出图**，
草编遮阳帽戴正、脸露出（`screenshots/v039_hat_result.png`）。

### RefMod（Ref2VA 页）

RefMod 是官方的「角色调制」文件：把几张参考图**固化成一个小文件**（0.17 MB / 928 tokens），
之后每次生成都带上它，比每次重编码参考图稳，还能和局部重绘、长视频叠加。

用法：Ref2VA 页 →「生成 RefMod…」→ 加 1~4 张同一角色的图 → 起个英文名 → 生成（实测 0.7 秒）。
生成后下拉里就能选，强度默认 1.0。

### 分镜（第 5 个页签）

![分镜](screenshots/v030_board.png)

多镜头连着讲一件事：

- 左边「新镜头」加一镜，右边填这一镜的提示词 / 时长 / 首帧 / 参考图 / RefMod
- 勾「**接上一镜**」= 把上一镜的最后一帧抽出来当这一镜的首帧（自动用 ffmpeg 抽），故事才连得上
- 生成时按顺序一镜一镜跑，进度条是**整部片**的百分比
- 跑完自动用 ffmpeg 拼成一个 mp4（先试无损 `-c copy`，不行再重编码）
- 「导出 storyboard.json」可以给命令行用：`tela render --shots @storyboard.json`

实测：两镜 39+39 帧 / 832×480 / 5 步，52 秒出 3.28 秒成片（h264 + aac，78 帧）。

## 资源自限（v0.3.1）

跟 h3-ncnn-Studio 一个思路：**开跑前预检 + 全程自限，绝不在运行中杀你的任务**。

| 什么时候 | 做什么 |
|---|---|
| 点「开始生成」前 | 可用内存 < 4 GB 或 显存空闲 < 2 GB → 弹一次提示，说清"可能爆显存/会卡"，让你选继续还是先去腾地方 |
| 启动 tela serve 时 | 设 `H3_HOST_PIN_LIMIT_MB` = 可用内存 − 4 GB，tela 到线就走 mmap 分页，不把整机吃光 |
| 每次请求 | 显存预算 0 = 自动算 **总显存 − 1 GB**（最少 6 GB），发给 tela 当硬上限，桌面还能动 |
| 运行中 | 可用内存掉到 1 GB 以下**只提醒一次**，任务照跑——停不停由你决定 |
| 状态栏 | 每 2 秒刷新「内存 可用/总 · 显存 空闲/总」，**带一位小数**（以前 914 MB 被整数除法显示成 0） |

预算留白可以自己改：参数区第五行「显存预算 / 内存上限」，填 0 就是自动。

## 已经替你处理掉的三个坑
1. **中文路径会崩**：tela 走 ANSI 读文件，路径里有中文会变成乱码。
   工具会自动把参考图**复制一份到 `data\refs\`（ASCII 名）**再交出去，原图不动，日志里写明转存了哪个。

2. **中文提示词过命令行会乱码**：工具**不走命令行**，走 HTTP JSON（UTF-8），中文直接可用。

3. **INT4 挂 LoRA 必须 `:branch`**：默认的 `:fold` 对预量化权重会报错。
   工具自动拼 `文件名:1.0:branch`。

   > `:fold` 是把 LoRA 补丁融进主权重再量化——INT4 权重已经量化死了，融不进去，所以会报错。
   > `:branch` 是运行时把补丁单独算一份再加回去，主权重不动，能用，只是多占一点显存。

4. **新版 tela（0.5.5 起）的 HTTP 接口默认禁止本地路径**（v0.4.7 修）：
   `tela serve` 收到 `refs` 里的本地文件会回 400
   `local file paths are not allowed over HTTP for 'refs'`。
   工具会自动扫一遍引擎，**认这个开关就补上裸参数 `--allow-local-paths`**（带值反而会被当成未知参数），
   老引擎没有这个开关就不加，两边都能跑。

另外：**输出绝不覆盖**——默认文件名带日期+时间戳、按天分目录，重名自动加 `_2`、`_3`。

## 界面上的名片

不生成的时候，下面日志框里显示的是品牌名片：左边 9 行文字（链接是蓝色、可点、可复制），
右边并排两张二维码（QQ 学习群 / ComfyUI 招生）。
点「开始生成」后名片消失、日志占满整框；**成功跑完自动切回名片，失败则保留诊断日志**
（双击日志框可以在「最近日志」和「名片」之间来回切）。

## 参数

| 参数 | 说明 |
|---|---|
| 宽高比 + 百万像素 | 像 ComfyUI 的分辨率选择器：选 16:9 / 9:16 / 1:1 等，再填总像素量（0.4 MP ≈ 832×480，**可以直接填，最高 16 MP**），宽高自动对齐 32，右边实时显示真实尺寸（局部重绘页不显示这两项，它按底图尺寸出图） |
| 时长(秒) | 自动换算帧数并**对齐到 tela 只认的 `17k+5`**，旁边显示真实时长 |
| 步数 | 见下面「画质」一节 |
| 种子 | -1 = 随机 |
| 显存预算 | 0 = 自动（总显存 − 1 GB，最少 6 GB，给桌面留活路）；也可填 `8192` 这类数值（MB） |
| 内存上限 | 0 = 自动（可用内存 − 4 GB）；对应 tela 的 `H3_HOST_PIN_LIMIT_MB`，超了它走磁盘分页而不是把整机吃光 |
| LoRA | 从模型目录 `loras\` 里选第 1 个，自动用 `:branch` 挂载。点旁边的「**多 LoRA…**」最多再挂 4 个（每个可调强度 0.1~2.0），一共 5 个，例如「加速 + 人物 + 风格」。**pi-H3 的 DWD 适配器不一样**：它自己走 `--dwd-adapter`，采样器自动切 piflow、步数 2/4；但 INT4 权重用不了，也不能和别的 LoRA 混用 |
| 参考缓存 | Ref2VA 反复用同一批参考图时提速（DnA，需 tela 0.4.24+） |

### 画质（有重影/糊就看这里）

默认是**快速档**：`lcm` 采样器 + 5 步，出得快但画面会糊、细节少。
改用「质量档」下拉：

| 档位 | 采样器 | 步数 | CFG | CRF | 832×480 / 3 秒约耗时 |
|---|---|---|---|---|---|
| 快速 | lcm | 5 | 1.0 | 18 | 15 秒 |
| 标准 | euler | 12 | 3.0 | 14 | 40 秒 |
| 高质量 | euler | 20 | 3.0 | 12 | 75 秒 |

也可以手动调：

- **采样器**：`lcm` 少步快、`euler` 质量好、`piflow` 给 pi-H3 用
- **步数**：euler 建议 12 起，20 明显更锐
- **CFG**：1.0 表示不引导；3 左右细节更足（高了会过饱和）
- **画质 CRF**：越小越清晰（12 很清晰，18 一般，0 无损），文件也更大

实测：同样提示词和参考图，5 步 lcm 出的画面发糊、裙子花纹糊成一片；
20 步 euler + CFG 3 + CRF 12 出来的花纹、头发丝、背景砖墙纹理都清楚。

### 按首图宽高比

Ref2VA 页勾「按首图宽高比」、FL2VA 页勾「按首帧宽高比」后，
会用参考图/首帧的宽高比生成，**总像素量保持你填的 W×H 不变**，宽高自动对齐 32。
比如填 832×480、参考图是 9:16 竖图 → 自动变成 480×832 附近。

## 已知限制

- 一次只能跑一个任务（接口是同步的，取消要等当前请求返回）。
- 界面关闭时会杀掉 `tela serve`，下次启动要重新加载 6 秒。
- Image 模式需要单独的 `minimax-h3-image-int4` 权重。
- 需要 NVIDIA 驱动支持 CUDA 12.8+；tela 包内自带 cublas/cudart，不用装 CUDA Toolkit。
- `ffmpeg` 要在 PATH 里（tela 用它封装 mp4）。没有也没关系：「环境检测」→「一键安装缺失项」
  会装到程序目录 `tools\ffmpeg\bin`，并自动加到 `tela serve` 的 PATH，不动系统环境变量。
- **真进度条要 tela 0.4.24+**；更老的内核自动退回 `/render`，功能都能用，只是进度条变跑马灯。
- **取消要关掉 tela serve**：tela 不支持中途取消（DELETE 正在跑的任务会被拒，409），
  所以点「取消」等于杀掉 serve，下次生成要重新加载权重。
- Viggle 视频编辑（角色互换 / 视频剪辑）基础流程已实测；**它用的是 INT8 权重，所以能挂 pi-H3 1.5 DWD 适配器**（实测 2 步 / 22 帧 26.9 秒，解码只 4 毫秒）。Ref2VA 那边的 INT4 权重挂不了 DWD。

## 从源码构建

```bat
build.cmd
```

只要 .NET Framework 4.x 自带的 `csc.exe`。源码：

- `H3Tela.cs`：核心工具（HTTP、路径、内存/显存、中文转存、不覆盖）
- `ServeHost.cs`：tela serve 进程管理（启动/健康检查/释放显存/给子进程补 ffmpeg PATH）
- `MainForm.cs`：界面
- `EnvCheck.cs`：环境检测判定 + 一键安装（ffmpeg / VC++ / 驱动页）
- `EnvForm.cs`：环境检测窗口
- `ModelDownloadForm.cs`：一键下载 tela 程序与模型
- `SelfTest.cs`：内置回归测试
- `Program.cs`：入口

```bat
tela-Studio.exe --selftest    :: 跑内置自检（44 项）
```

### 无人值守（CLI）

```bat
tela-Studio.exe --auto-run --mode ref2va ^
  --refs "E:\pic\a.png;E:\pic\b.png" ^
  --prompt "中文提示词" ^
  --w 832 --h 480 --sec-ms 2000 --steps 5 ^
  --lora pika_h3_flex_ref2va_v1_bf16.safetensors ^
  --out "E:\out\x.mp4" ^
  --tela "E:\h3-tela\tela\bin\tela.exe" ^
  --models "E:\h3-tela\models"
```

`--mode` 可选 `ref2va` / `fl2va` / `image` / `viggle` / `inpaint` / `board`；
FL2VA 用 `--first <path>`（`--last` 可空）。
跑完自动退出，退出码 0 = 成功。中英文提示词都可以，走的是 Unicode 参数 + JSON。

v0.3.0 新增的无人值守参数：

```bat
:: 局部重绘
tela-Studio.exe --auto-run --mode inpaint --canvas 底图.png ^
  --mask "蒙版.png:feather=12" --denoise 0.6 --facefix ^
  --prompt "..." --steps 6 --out 出图.png

:: RefMod（Ref2VA 时带上）
tela-Studio.exe --auto-run --mode ref2va --refs a.png --refmod 角色名:1.0 ...

:: 分镜（storyboard.json 格式和 tela 的 --shots 一样）
tela-Studio.exe --auto-run --mode board --shots storyboard.json --out 成片.mp4
```

`--tab <ref2va|fl2va|image|viggle|inpaint|board>` 可以只打开某个页签（不做别的）。

## 许可

- **本工具（界面）**：MIT。
- **tela**：只调用，不包含；其许可见 [sfumato-ai/tela](https://github.com/sfumato-ai/tela)。
- **MiniMax-H3 模型权重**：受 MiniMax H3 Community License 约束，商用前请自行阅读。
- 本仓库**不含**任何模型文件。
