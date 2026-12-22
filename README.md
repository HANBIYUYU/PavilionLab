# Pavilion Lab 开发与验收报告

## 摘要

本报告记录在原有手动 Demo 上新增**在线彩色体素地图、前沿探索及可选 CLIP/Qwen 文本检索**的开发内容、构建验收结果与已知限制。原始 `README.md` 未改动，仍作为手动 Demo 和既有接口的基线说明；本报告第 1–4 节保留其必要背景，第 5 节起为本次开发内容。验收截图、日志与 F9 归档索引见 `Verification/REPORT.md`。

新增功能不依赖原 SmartCity2026 目录、ROS、完整 SLAM、模型权重或账号服务即可运行手动 Demo、建图和探索。模型为可选本地 Python 进程；关闭或缺少权重时，其余页面仍可工作。文中“检测”和“分割”是**带遮挡的仿真真值基线**，未接入 YOLO、SAM 或开放词汇识别；CLIP 检索为真实模型推理，不将真值名称作为模型预测。

## 1. 打开与操作

本地完整副本可直接打开。**GitHub 为源码版**，不包含第三方展馆、Lite3 模块、含模型引用的生成场景或实跑快照。从 GitHub 克隆后，须先关闭 Unity，再从具有相应使用许可的 SmartCity2026 副本导入素材：

```powershell
.\Tools\Import-PavilionAssets.ps1 -SmartCityProject 'D:\Project\SmartCity2026\UnityProject'
```

脚本只读取来源工程，保留已有本地资源和 Unity `.meta`。安装对应 Unity 版本后，使用 **Pavilion Lab → Open Demo** 从准备好的展馆场景生成 Demo。没有包含已导入展馆和 Lite3 的合法副本时，克隆源码不等同于可直接运行的完整工程。

运行条件与步骤：

1. 安装 **Unity 6000.0.84f1**（Unity 6，与迁移来源一致）。仅在打包 Windows Player 时安装 Windows Build Support。工程使用 **Built-in Render Pipeline**，不得转换为 URP/HDRP；语义采集依赖 Built-in 的 replacement shader。
2. 在 Unity Hub 中添加含 `Assets`、`Packages`、`ProjectSettings` 的 `PavilionLab` 文件夹。首次导入约 2.2 GB 供应商素材，可能较慢；建议预留至少 15 GB 给项目、编辑器缓存和打包临时数据。首开可能需要联网下载 Unity 包。
3. 双击 `Assets/PavilionLab/PavilionDemo.unity`，或选择菜单 **Pavilion Lab → Open Demo**。按 **Play**，点击 **Game** 视图取得键盘焦点。建议 Game 视图使用 16:10 或 16:9，窗口至少 1280×720。
4. 默认站立，朝会展馆中央走廊。可先向前走数米，再转向两侧展台和座椅。左侧为独立跟拍视角，右侧三张图为机器狗第一视角。相机不可见物体不应在该帧出现框或实例像素。

| 操作 | 按键 |
|---|---|
| 前进／后退／左右平移 | `W` / `S` / `A` / `D` |
| 左转／右转 | `Q` / `E` |
| 站立／趴下 | `Space` |
| 回出生点并清除显示轨迹 | `R` |
| 导出一组同步数据和当前轨迹 | `F9` |

青线表示已走过路径，不是建议路线；右下显示机器人 Unity 世界三轴位置。深度预览仅用于读图，浅色较近、蓝色较远，深色空白表示无有效回波。极小可见目标框可能仅出现在导出数据中，界面会隐藏过小框和标签以减少杂乱。

## 2. 感知读数来源与限制

- **素材来源**：展馆取自 SmartCity2026 中已导入并整理地板碰撞的 `Conference - exhibition pavilion and stands`，未重复导入 `.unitypackage`。Lite3 保留原有仿真运动模块：刚体、足端支撑、IK、站趴和键盘控制。主层地面约 `Y=0.40 m`，起点 `(47, 0.88, 1)`，朝 `+X`；楼梯、夹层不纳入 Demo 验收范围。
- **采集**：机载相机以约 5 Hz 输出 320×180 RGB 和同分辨率几何缓冲。同一帧姿态和内参产生 RGB、前向深度、类别与实例 ID。**RGB 可见至 120 m；深度和真值标注仅在 0.03–15 m 有效**。远处模型可出现在 RGB 中，但不作为有深度或有真值实例的观测。相机不渲染机器狗自身；跟拍画面与真值采集相互独立。
- **标注**：沿用 SmartCity 对象名称规则和替换材质思路，从模型名推导展品、座椅、桌子、展台/展板、玻璃、地面和建筑。非穷尽式人工标注；未知物体可保留深度而无类别。玻璃按传感器替换规则作为表面参与深度和遮挡，不模拟真实 RGB-D 的透射或反射。特殊写法材质可能无替换通道。
- **目标框**：由 `instances` 中当前可见像素聚合，最少 12 个像素才输出。完全遮住的对象不出框；部分遮住对象仅按可见区域求框。不使用 Unity 完整物体包围盒。默认实例为被命名规则命中的渲染部件；多网格需统一 ID 时，在对象根节点挂 `SemanticLabel`，配置类别和显示名，子渲染部件共享该实例。ID 在同一次运行内稳定，不应作为跨场景版本的长期数据库主键。
- **授权**：展馆及 Lite3 模型沿用各自原有许可；复制到本地学习副本不代表可公开上传或再分发。分享前须确认素材许可；如不允许分发，仅分享新增脚本和接入说明，由使用者自行导入有权使用的素材。

## 3. 数据接口与导出格式

运行时订阅 `PavilionDemo.FrameReady`，或读取 `LatestFrame`。`RgbdFrame` 数组每帧新建，消费者应视为只读。`PavilionDemo.Robot` 提供 `RobotPlatform`；切换程序控制时先关闭手动输入，再通过 `SetControlInput(forward, right, rotate)` 下达 `[-1, 1]` 指令，退出时调用 `StopControl()`。

按 `F9` 的快照在 `Application.persistentDataPath/Captures/` 下以日期时间命名，实际路径打印在 Unity Console。Windows 默认数据目录通常为 `%USERPROFILE%\AppData\LocalLow\PavilionLab\Pavilion Lab`。自动化测试可另指定输出目录。

| 文件 | 格式、坐标或用途 |
|---|---|
| `rgb.png` | 标准 RGB PNG；常见图像库解码后第 0 行在顶部。运行时 `RgbdFrame.rgb` 为连续 RGB24，按底行开始。 |
| `depth_mm.u16` | 320×180，无头，小端 `uint16`，底行开始；0 无效，非 0 为光轴方向深度，单位 mm，非欧氏测距。 |
| `classes.u8` / `instances.u16` | 同分辨率、同底行起点；类别 `uint8`，实例小端 `uint16`；0 表示无标签或无对象实例。 |
| `semantic.png` / `depth_preview.png` | 观察用调色图，不用于计算或读取真实深度。 |
| `frame.json` | 帧编号、仿真秒、`fx/fy/cx/cy`、相机及机器人世界位置与四元数、类别顺序、可见框。`farMetres` 为几何量程，`rgbFarMetres` 为 RGB 远裁剪。框原点在左下，`x/y/width/height` 单位为像素；接入常见顶行图像库时 `top = height_image - (y + height_box)`。 |
| `trajectory.csv` | 世界位姿样本，累计移动约 0.12 m 后追加；每行含仿真秒、米制位置和 `qx,qy,qz,qw`，非每相机帧一行。 |

坐标约定：Unity 相机局部 `+X` 向右、`+Y` 向上、`+Z` 向前。使用左下原点整数像素 `(x,y)`，取像素中心 `(x+0.5,y+0.5)`。前向深度为 `z` 米时，局部点为 `((x+0.5-cx)*z/fx, (y+0.5-cy)*z/fy, z)`，再以相机四元数旋转并加世界位置；也可直接调用 `RgbdFrame.TryUnproject`。不得用机器人根节点位姿代替相机位姿。

本地完整副本的 `ExampleCapture/` 附有一组 Windows Player 实跑快照，可在不启动 Unity 时测试读取、反投影或模型接入；该目录不上传 GitHub。

## 4. 代码入口与验证

| 入口 | 职责 |
|---|---|
| `Assets/PavilionLab/PavilionDemo.unity` | 唯一入门 Demo 场景，含展馆、Lite3、跟拍相机和控制台。 |
| `Assets/PavilionLab/SemanticLabel.cs` | 类别表、名字规则、实例 ID 与手动覆盖标注。 |
| `Assets/PavilionLab/RgbdCapture.cs` | 同步感知、可见框、像素反投影和可订阅帧数据。 |
| `Assets/PavilionLab/PavilionDemo.cs` | 键盘环境、机载显示、轨迹与 F9 快照；含短程实走验证。 |
| `Assets/PavilionLab/Editor/PavilionLabProject.cs` | 独立 Demo 生成和 Windows Player 构建入口。 |
| `NEXT_AGENT.md` | 交给后续 agent 的完整提示词。 |

手动验收：开场深度与语义非黑屏；转向时 RGB、语义边缘与框一致；走几步后青线增长且不穿过障碍；按 `F9` 检查导出文件；按 `R` 重置位置和青线。`Space` 进入趴下时移动指令不生效。

可选 Windows 自动验收（PowerShell，先替换 Unity 路径；关闭正在打开此项目的编辑器）：

```powershell
$project = (Get-Location).Path
$unity = 'C:\path\to\6000.0.84f1\Editor\Unity.exe'
$env:PAVILION_BUILD_OUTPUT = Join-Path $project 'Builds\Windows'
& $unity -batchmode -nographics -quit -projectPath "$project" `
  -executeMethod PavilionLab.Editor.PavilionLabProject.BuildWindows `
  -logFile "$project\unity-build.log"
```

构建完成后，用独立输出目录启动短程验证。必须保留图形设备，**不要**给 Player 传 `-nographics`：

```powershell
$smoke = Join-Path $env:PAVILION_BUILD_OUTPUT 'Smoke'
& "$env:PAVILION_BUILD_OUTPUT\PavilionLab.exe" -batchmode -force-d3d11 `
  -screen-width 1440 -screen-height 900 -pavilionSmoke "$smoke" `
  -logFile "$env:PAVILION_BUILD_OUTPUT\player.log"
```

验证会命令同一 Lite3 接口直行，输出前后两份快照、`result.txt` 和由 Player 离屏渲染的跟拍图 `chase.png`，不从隐藏窗口抓桌面画面。该验证不是自主探索，不代表通用避障或全馆已测试。日常运行不传 `-pavilionSmoke`，使用手动模式。

**本机结果**：Unity 6000.0.84f1 / Windows x64 / D3D11 构建和实跑通过。Lite3 位移 2.744 m、记录 21 个轨迹点、输出 23 帧；结束样本有 21 个可见框和 82.5% 有效深度像素。逐框核对可见实例像素和坐标，地面反投影高度中位数 0.401 m。外层地面 `SM_ground` 保留一条原资产超长碰撞三角形警告；本次仅验证主廊，未逐键测试键盘和全馆通行。随附预览图由真实跟拍渲染和同步传感器数据拼成，不是隐藏窗口整屏截图。

## 5. 在线语义地图、前沿探索与文本检索

运行后顶部标签栏切换 **MANUAL / MAP / EXPLORE / QUERY**。默认仍为原手动模式；`PavilionDemo.Start` 动态挂载 `PavilionSemanticLab`，无需改场景或重新保存场景。`WASD/QE/Space/R` 和 `F9` 保持可用；`R` 仍只复位机器狗/轨迹到出生点，**不清空已观测地图**；清空地图在 MAP 页 `CLEAR MAP`。

### 5.1 页面功能

| 页面 | 作用 |
|---|---|
| **MANUAL** | 原手动 Demo、RGB/深度/语义三张机载图和可见 GT 框。语义地图位于单独 9 层，不进入机载相机和跟拍相机。 |
| **MAP** | 斜俯视增量彩色体素、观测物体细线框、观测轨迹、机器人三角标记。显示空闲面积、体素数、物体节点、占据/安全格、当前帧 RGB 和实例掩码。 |
| **EXPLORE** | `START / PAUSE / RESUME / STOP + MANUAL`、仿真 ×1/×2/×4、当前 A* 路径、前沿十字、目标环、机器人标记、规划指标与最近日志。 |
| **QUERY** | 输入完整句子或关键词（中英文均可），如 `我想找一把可以坐的椅子`、`桌子在哪里？`、`exhibition stand`；显示 Qwen 改写词、实际发送给 CLIP 的 prompt、Top-K、选中物体第一视角裁剪与原始余弦。点击结果行切换选中框。 |

### 5.2 在线地图与规划边界

- **只输入观测**：`PavilionSemanticLab` 订阅 `PavilionDemo.FrameReady`。建图/规划只读 `RgbdFrame` 的 RGB、深度、相机位置与四元数、实例/类别掩码；不读取场景渲染器全集、隐藏物体框、完整网格或预生成导航数据。`SemanticIndex` 原有场景标注仅用于仿真真值和实例 ID。
- **范围**：仅主廊一段及两侧相邻展台。以出生点 `(47, 0.88, 1)` 为参照，平面范围 x `40.5…60.5 m`、z `-8.5…10.5 m`（80×76 个 0.25 m 栅格）；起点改变时范围相对起点平移。边界外几何和前沿不参与规划；为有限演示，非全馆导航。
- **体素**：0.10 m 稀疏体素；深度像素按 3 像素步长反投影，体素中心世界坐标固定，颜色取多次有效观测平均；高度限制 `0.36…3.15 m`，2D 范围外丢弃。每个体素记录最近非零实例 ID 供相似度着色；无实例归属的地面/建筑保持真实 RGB。
- **空闲/占据**：0.25 m 栅格。每个深度采样沿相机到命中点的平面射线路径给空闲证据（重复证据封顶）；命中高度位于 `0.46…1.36 m`（机体+脚底高度带）的格子给占据证据。地板约 0.40 m，落在高度带以下；高出地板 0.06 m 以上的矮台阶/展台底座进入低高度带，不因“机身能跨过”而误当空闲。
- **安全通行**：A* 只接受有“空闲证据”且距最近占据格满足 3 格膨胀（平方半径 10，约 0.75 m 夹持）的格子；未知格从不视为可通行。八邻域，斜走不允许切角。障碍净空不足时宁可走远路或停住。
- **前沿**：安全格中与未知格八邻接的格子聚成 8 连通团；忽略边界环与离机器人不足 3 格的同格目标。A* 计算到每个团的最近可达格，取代价最低者；选定后**保持该前沿格**直到抵达、被新观测消除或不可达，避免相邻前沿间来回切换。规划每 0.80 仿真秒刷新。
- **执行**：通过 `RobotPlatform.SetControlInput(forward, right, 0)` 执行。为避开四足模型在 ×4 倍速下偏航闭环的极限环，路径跟踪采用平台已文档化的平面平移：目标速度按前进/侧移速度反解为输入，按航点视线简化并夹持。退出探索、切 MANUAL 或按 `STOP + MANUAL` 会 `StopControl()` 并恢复手动输入。未接入 SLAM、里程计优化、成本地图或全局定位。
- **遇障**：每 1.5 仿真秒检查位移；有位移指令却低于 0.09 m 时，`StopControl → 避免该目标周围 3×3 格 → 重选其他可达前沿`。连续 3 次停住进入 `BLOCKED`（安全停机，页面提示可手动接管）；无可达前沿则连续确认 3 次后进入 `COMPLETE`。两种状态均以零倍速冻结仿真，接受查询。
- **倍速**：`Time.timeScale = 1/2/4` 仅作用于 EXPLORE 行驶期；PAUSE/MAP/QUERY/COMPLETE/BLOCKED 为 0，MANUAL 为 1。`RgbdCapture` 的 5 Hz 调度改为仿真时间 `Time.timeAsDouble`，即 ×4 时仍约每 0.2 仿真秒采样一次（真实帧率跟不上时不补拍旧帧），空间采样与运动速度不因倍速变稀。
- **物体节点**：以 `instanceId` 为键跨帧合并，记录首末帧/仿真秒、观测次数、总可见像素、所有有效深度点的世界边界。`bounds` 始终为**已观测点**的 AABB，不是 Unity 完整物体包围盒。首次/显著更清晰观测更新最佳裁剪；裁剪按掩码保留前景，其余填中性灰（124/126/130），再加约 24% 上下文边距。每次最佳裁剪更新会重新请求 CLIP 图像向量。

### 5.3 模型配置、数据边界和检索

默认本地模型：

- **CLIP ViT-B/16**（`openai/clip-vit-base-patch16`，`Models/clip-vit-base-patch16`，约 599 MB 权重）：仅编码物体 RGB 裁剪与查询文本。
- **Qwen2.5-0.5B-Instruct**（`Qwen/Qwen2.5-0.5B-Instruct`，`Models/Qwen2.5-0.5B-Instruct`，约 988 MB 权重）：仅将用户查询改写为英文物体词和短 CLIP 描述，不回答查询、不控制机器人。

模型服务为**可选本地 Python 进程**：`Tools/SemanticService/serve.py` 在 `127.0.0.1:8765` 提供 `/health`、`/embed_image`、`/query`。Unity 启动时先检查端口；无服务时才自动用 `python` 启动，并从进程 stdout/stderr 排空日志。服务退出或未安装依赖时，手动、地图和探索仍工作；QUERY 页状态条显示离线原因。无公网推理、API Key 或账号。

```powershell
# 一次性安装 Python 依赖（本机已有可通过；Python 3.10+）
python -m pip install -r .\Tools\SemanticService\requirements.txt
# 可选：重新下载/迁移权重。若直连不可用，先设置可用的 HF_ENDPOINT 镜像。
python .\Tools\SemanticService\download_models.py
# 也可手动起服务；Unity 检测到已运行的 8765 服务不会重复启动
.\Tools\Start-SemanticService.ps1
```

命令行/环境覆盖：`-pavilionNoModels` 禁止自动启动；`-pavilionModels <目录>` 或 `PAVILION_MODELS_DIR` 指定权重目录；`-pavilionClipModel` 指定 CLIP 子目录；`-pavilionModelPort` 改端口；`PAVILION_PYTHON` 指定 Python。手动启动的模型服务不随 Unity 退出；Unity 自启进程在 `OnDestroy` 结束。

检索流程与边界：

1. Qwen 接收查询文本，按系统提示/少样本示例返回 `{"terms":[...],"captions":[...]}`。输入可为完整问句：本地服务实测 `我想找一把可以坐的椅子` 改写为 `chair`，`这个展馆里哪里有桌子？` 改写为 `table`，`请帮我找一下展台在哪里` 改写为 `exhibition stand`，`有没有红色的椅子？` 改写为 `chair / red chair`。Qwen 仅做检索词汇改写，不负责回答物品位置；位置由地图选中节点和 3D 框给出。服务同时返回 `rawResponse` 和是否使用 LLM，便于核查。
2. CLIP 仅编码上述 prompts；Unity 用局部服务回传的 512 维归一化向量，对**已建立且有 `crop` 的物体节点**存有的图像向量计算余弦；取每物体在所有 prompts 上的最大余弦。**真值 `groundTruthLabel` 仅用于界面显示/离线核对，不进入 Qwen、CLIP、embedding 或排序。**
3. `similarity` 为原始余弦，不是概率。显示色范围固定为**低 0.18 → 高 0.28**（蓝→青→黄），高于 **0.23** 才进入 Top-K；低于阈值显示 `NO RESULT` 及最佳余弦。阈值/颜色范围为 `PavilionSemanticLab` 内常量，已按实际 B/16 分布调整，不应将颜色视为校准置信度。
4. 点云中属于有向量实例的体素按该实例显示色重着色，无向量实例/背景降为灰蓝；物体框同理。选中物体另加米白描边。结果行按余弦降序，最多显示 7 行，点击切换斜俯视选中框和右侧裁剪证据。
5. 已知限制：合成展馆裁剪分辨率低、纹理简单、同类物体外观相近；零样本 CLIP 的 Top-1 会受真值标注噪声影响（如部分“table”外观也像展台），低分/混类结果应视为模型原样输出，未做人工重排或真值过滤。仅支持已实例化类别；植物/花饰在现有实例索引中为 `Unknown`，不保证“植物”查询有结果。

### 5.4 F9 附加导出

原 `rgb.png`、`semantic.png`、`depth_preview.png`、`depth_mm.u16`、`instances.u16`、`classes.u8`、`frame.json`、`trajectory.csv` 格式不变。F9 和 MAP 页 `EXPORT F9` 额外写入：

| 文件 | 内容 |
|---|---|
| `semantic_map.json` | 体素/栅格规格、范围、帧数、空闲面积、占据格数、体素数、每个节点真值标签/观测数/AABB/是否已有 CLIP 向量/上次查询余弦。 |
| `occupancy.u8` | 80×76 行优先（先 z 后 x），0 未知、1 空闲、2 占据；与 `semantic_map.json` 的 scope 对应。安全格/膨胀未写入，可用相同规则复算。 |
| `semantic_objects/object_<id>.png` | 每个观测物体最后一次最佳裁剪（顶行在前，前景原 RGB、灰背景）。不含相机位姿或场景对象引用。 |
| `semantic_query.json` | 最近查询的原文、Qwen terms/prompts、阈值、matched/embedded 数、Top-12 余弦及是否过阈值。 |

### 5.5 自动验收入口

构建（先关闭已打开该工程的 Unity 编辑器）：

```powershell
$project = (Get-Location).Path
$env:PAVILION_BUILD_OUTPUT = Join-Path $project 'Builds\Windows'
& 'F:\Unity\Editor\Unity.exe' -batchmode -nographics -quit -projectPath $project `
  -executeMethod PavilionLab.Editor.PavilionLabProject.BuildWindows -logFile "$project\Logs\build-windows.log"
```

默认手动冒烟测试与原 README 第 4 节相同。语义自动实跑使用窗口模式（`-batchmode` 下截图为黑，不能作为画面证据）：

```powershell
$out = Join-Path $project 'Verification\auto'
& "$project\Builds\Windows\PavilionLab.exe" -screen-fullscreen 0 -screen-width 1440 -screen-height 900 `
  -force-d3d11 -pavilionAuto $out -logFile "$out\player.log"
```

`-pavilionAuto` 不是正常入口，仅把 UI 按钮相同的 `StartExploration/SetSpeed/SetMode/RunQuery` 调用串起来，不读取场景对象。它先在 ×4 下运行前沿探索直到 `COMPLETE` 或 `BLOCKED`（安全停机也判作探索结束，`result.txt` 记录实际 phase），再等待全部物体嵌入，实际查询 `椅子`、`table`、`exhibition stand`，最后回 MANUAL 并按一次导出。写入 `02_explore_running.png`、`03_explore_finished.png`、`01_map.png`、`04_query_*.png`、`05_manual_preserved.png`、`result.txt`。自动运行期间 UI 标签/停止/倍速按钮和 `R` 被锁住，避免无人值守误点打断；正常启动不锁。

### 5.6 本机新增实测结果（2026-12-22）

- **最终窗口实跑**（`report/final_result.txt`，Unity 6000.6.9f1 / Windows x64 / D3D11，1440×900，RTX 5060 Laptop CUDA）：`PASS exploration=Blocked frames=625 voxels=25049 objects=34 embedded=34 matched=17 query="display stand" timeScale=1`。本轮在 ×4 仿真速度下构建主廊与两侧展台地图，结束时已观测空闲面积 **166.5 m²**、占据格 384、34 个节点全部获得 CLIP 向量；机器狗走到 `(58.48, −5.55) m` 的展台狭窄区域后连续 3 次低位移，按设计 `StopControl` 并进入 `BLOCKED` 安全停机（页面提示可手动接管，未继续硬撞）。完整结果摘要见 `report/final_result.txt`；完整日志及原始 F9 导出仍只保留在被忽略的本地 `Verification/final/`，索引见 `Verification/REPORT.md`。
- **同版本另一次实跑**（`report/complete_run_result.txt`）：探索进入 `COMPLETE · no reachable observed frontier`，记录 **601 帧、25,839 体素、35 个物体节点且全部已嵌入 CLIP**。该次运行在收紧匹配阈值之前，查询面板 matched 数（24/21/25）属于旧 0.21 阈值；最终阈值/查询统计以 `report/final_result.txt` 及同目录查询 JSON 为准。该结果证明规划器在另一条实际路径上也能穷尽可达前沿，而 `final` 的 `BLOCKED` 为设计要求的安全停。
- **最终查询**（同一份 `final` 地图，阈值 0.23，颜色范围 0.18→0.28）：
  - `椅子` → Qwen `terms=["chair"]` → 9 个过阈值；Top-3 为 `#323 chair 0.285`、`#322 chair 0.275`、`#228 stand / display 0.248`（同类多实例同时返回，前两名均为椅子）。
  - `table` → 4 个过阈值；Top-3 为 `#316 table 0.271`、`#457 stand / display 0.244`、`#323 chair 0.243`。
  - `display stand` → Qwen `terms=["exhibition stand","display stand"]`，3 prompts → 17 个过阈值；Top-3 为 `#457 stand / display 0.270`、`#316 table 0.260`、`#228 stand / display 0.256`。Top-1 均为仿真真值对应类别的观测节点；低分候选仍可能混入外观相近的展台/桌类，详见 5.3 限制。
- **手动回归**：`report/smoke_result.txt` 为 `PASS displacement=2.745m trajectory=21 frames=23 boxes=21 validDepth=47561 chaseRender=True`（与迁移基线的位移/轨迹点/帧数一致，可见框数随随机步行瞬时姿态为 20–21）。原 `-pavilionSmoke` 仍通过；进入 MANUAL 后跟拍与机载 RGB 不再被 9 层语义叠层污染。
- **冷启动联调**（`report/autostart_result.txt`）：停止外部模型服务后启动构建好的 Player；其成功自启 `StreamingAssets/SemanticService/serve.py`，日志显示 `clip-vit-base-patch16 + Qwen2.5-0.5B-Instruct on cuda` 就绪，实跑 `PASS exploration=Blocked frames=650 voxels=25664 objects=38 embedded=38 matched=17`，并在 Player 退出后结束自启 Python 进程（8765 端口不再响应）。该次另一路径的 `display stand` Top-1 为 `#229 table`（外观近似误排），再次说明零样本 CLIP 排序不是可靠的实例分类器；检索数字以 `final` 的三次查询为主。
- **真实截图与报告附件**：关键截图、结果摘要和最终语义/查询 JSON 已复制到不被忽略的 `report/` 目录，索引见 `report/README.md`。完整本地归档、日志和原始 F9 数据仍在被忽略的 `Verification/` 下，索引见 `Verification/REPORT.md`。

![斜俯视彩色体素地图与观测物体框](report/01_map.png)

![前沿探索结束画面](report/03_explore_finished.png)

![中文“椅子”查询的 Top-K、相似度着色与裁剪证据](report/04_query_chair_zh.png)

![display stand 查询结果](report/04_query_display_stand.png)
