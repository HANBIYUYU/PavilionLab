# Pavilion Lab 开发与验收报告

## 摘要

本报告要回答的问题是：在原有手动 Demo 之上，新增的在线彩色体素地图（体素即把空间离散成小立方体）、前沿探索（前沿即已知安全区域与未知区域的交界）及可选 CLIP/Qwen 文本检索（CLIP 是一种图文向量模型）分别解决了什么问题、如何实现、本次运行观察到了什么，以及在什么条件下成立或不成立。

本报告第 1–4 节保留原手动 Demo 与既有接口的必要背景，第 5 节起为本次开发内容。可随源码提交的截图与结果附件见同目录的 [README.md](README.md)；完整本地验收归档（含日志与原始 F9 导出）见 `../Verification/REPORT.md`。

新增功能不依赖原 SmartCity2026 目录、ROS、完整 SLAM、模型权重或账号服务即可运行手动 Demo、建图和探索。模型为可选本地 Python 进程；关闭或缺少权重时，其余页面仍可工作。文中“检测”和“分割”是**带遮挡的仿真真值基线**，未接入 YOLO、SAM 或开放词汇识别；CLIP 检索为真实模型推理，不将真值名称作为模型预测。上述边界决定了本报告的结论应限定为：手动 Demo、在线建图、前沿探索与可选文本检索在本次验收环境中的表现，而非通用自主导航或开放词汇识别能力。

## 1. 打开与操作

本节要回答的是：在什么条件下可以打开并运行本 Demo，哪些操作是安全要求，哪些显示只用于读图。

本地完整副本可直接打开。**GitHub 为源码版**，不包含第三方展馆、Lite3 模块、含模型引用的生成场景或实跑快照。从 GitHub 克隆后，须先关闭 Unity，再从具有相应使用许可的 SmartCity2026 副本导入素材；导入命令见附录 A.1。脚本只读取来源工程，保留已有本地资源和 Unity `.meta`。安装对应 Unity 版本后，使用 **Pavilion Lab → Open Demo** 从准备好的展馆场景生成 Demo。没有包含已导入展馆和 Lite3 的合法副本时，克隆源码不等同于可直接运行的完整工程。

运行条件与步骤需要同时满足版本、渲染管线和窗口条件：

1. 安装 **Unity 6000.0.84f1**（Unity 6，与迁移来源一致）。仅在打包 Windows Player 时安装 Windows Build Support。工程使用 **Built-in Render Pipeline**，不得转换为 URP/HDRP；语义采集依赖 Built-in 的 replacement shader。
2. 在 Unity Hub 中添加含 `Assets`、`Packages`、`ProjectSettings` 的 `PavilionLab` 文件夹。首次导入约 2.2 GB 供应商素材，可能较慢；建议预留至少 15 GB 给项目、编辑器缓存和打包临时数据。首开可能需要联网下载 Unity 包。
3. 双击 `Assets/PavilionLab/PavilionDemo.unity`，或选择菜单 **Pavilion Lab → Open Demo**。按 **Play**，点击 **Game** 视图取得键盘焦点。建议 Game 视图使用 16:10 或 16:9，窗口至少 1280×720。
4. 默认站立，朝会展馆中央走廊。可先向前走数米，再转向两侧展台和座椅。左侧为独立跟拍视角，右侧三张图为机器狗第一视角。相机不可见物体不应在该帧出现框或实例像素。

操作按键如下表所列；表中保留完整按键映射，正文不再逐项展开。

| 操作 | 按键 |
|---|---|
| 前进／后退／左右平移 | `W` / `S` / `A` / `D` |
| 左转／右转 | `Q` / `E` |
| 站立／趴下 | `Space` |
| 回出生点并清除显示轨迹 | `R` |
| 导出一组同步数据和当前轨迹 | `F9` |

青线表示已走过路径，不是建议路线；右下显示机器人 Unity 世界三轴位置。深度预览仅用于读图，浅色较近、蓝色较远，深色空白表示无有效回波。极小可见目标框可能仅出现在导出数据中，界面会隐藏过小框和标签以减少杂乱。因此，界面显示适合观察与操作，精确核对仍应以导出数据和日志为准。

## 2. 感知读数来源与适用范围

本节要回答的是：感知读数从哪里来、哪些读数可作为观测、哪些只在有限范围内有效。

**素材来源**方面，展馆取自 SmartCity2026 中已导入并整理地板碰撞的 `Conference - exhibition pavilion and stands`，未重复导入 `.unitypackage`。Lite3 保留原有仿真运动模块：刚体、足端支撑、IK、站趴和键盘控制。主层地面约 `Y=0.40 m`，起点 `(47, 0.88, 1)`，朝 `+X`；楼梯、夹层不纳入 Demo 验收范围。

**采集**方面，机载相机以约 5 Hz 输出 320×180 RGB 和同分辨率几何缓冲。同一帧姿态和内参产生 RGB、前向深度、类别与实例 ID。**RGB 可见至 120 m；深度和真值标注仅在 0.03–15 m 有效**。远处模型可出现在 RGB 中，但不作为有深度或有真值实例的观测。相机不渲染机器狗自身；跟拍画面与真值采集相互独立。这一做法的直接后果是，远处 RGB 可见物体不会被当作有深度或真值实例的观测。

**标注**方面，沿用 SmartCity 对象名称规则和替换材质思路，从模型名推导展品、座椅、桌子、展台/展板、玻璃、地面和建筑。非穷尽式人工标注；未知物体可保留深度而无类别。玻璃按传感器替换规则作为表面参与深度和遮挡，不模拟真实 RGB-D 的透射或反射。特殊写法材质可能无替换通道。

**目标框**由 `instances` 中当前可见像素聚合，最少 12 个像素才输出。完全遮住的对象不出框；部分遮住对象仅按可见区域求框。不使用 Unity 完整物体包围盒。默认实例为被命名规则命中的渲染部件；多网格需统一 ID 时，在对象根节点挂 `SemanticLabel`，配置类别和显示名，子渲染部件共享该实例。ID 在同一次运行内稳定，不应作为跨场景版本的长期数据库主键。

**授权**方面，展馆及 Lite3 模型沿用各自原有许可；复制到本地学习副本不代表可公开上传或再分发。分享前须确认素材许可；如不允许分发，仅分享新增脚本和接入说明，由使用者自行导入有权使用的素材。

综上，本节读数的适用范围由 RGB 远裁剪、深度与真值量程、可见像素阈值和素材许可共同限定；这些限定不进入建图与规划判断，但决定了验收结论能覆盖到哪里。

## 3. 数据接口与导出格式

本节要回答的是：运行时消费者如何读取帧数据，F9 导出文件各字段是什么含义，坐标与像素原点如何约定。

运行时订阅 `PavilionDemo.FrameReady`，或读取 `LatestFrame`。`RgbdFrame` 数组每帧新建，消费者应视为只读。`PavilionDemo.Robot` 提供 `RobotPlatform`；切换程序控制时先关闭手动输入，再通过 `SetControlInput(forward, right, rotate)` 下达 `[-1, 1]` 指令，退出时调用 `StopControl()`。

按 `F9` 的快照在 `Application.persistentDataPath/Captures/` 下以日期时间命名，实际路径打印在 Unity Console。Windows 默认数据目录通常为 `%USERPROFILE%\AppData\LocalLow\PavilionLab\Pavilion Lab`。自动化测试可另指定输出目录。

下表列出导出文件的格式、坐标或用途；正文只强调其中会影响反投影和读图判断的约定。

| 文件 | 格式、坐标或用途 |
|---|---|
| `rgb.png` | 标准 RGB PNG；常见图像库解码后第 0 行在顶部。运行时 `RgbdFrame.rgb` 为连续 RGB24，按底行开始。 |
| `depth_mm.u16` | 320×180，无头，小端 `uint16`，底行开始；0 无效，非 0 为光轴方向深度，单位 mm，非欧氏测距。 |
| `classes.u8` / `instances.u16` | 同分辨率、同底行起点；类别 `uint8`，实例小端 `uint16`；0 表示无标签或无对象实例。 |
| `semantic.png` / `depth_preview.png` | 观察用调色图，不用于计算或读取真实深度。 |
| `frame.json` | 帧编号、仿真秒、`fx/fy/cx/cy`、相机及机器人世界位置与四元数、类别顺序、可见框。`farMetres` 为几何量程，`rgbFarMetres` 为 RGB 远裁剪。框原点在左下，`x/y/width/height` 单位为像素；接入常见顶行图像库时 `top = height_image - (y + height_box)`。 |
| `trajectory.csv` | 世界位姿样本，累计移动约 0.12 m 后追加；每行含仿真秒、米制位置和 `qx,qy,qz,qw`，非每相机帧一行。 |

坐标约定为：Unity 相机局部 `+X` 向右、`+Y` 向上、`+Z` 向前。使用左下原点整数像素 `(x,y)`，取像素中心 `(x+0.5,y+0.5)`。前向深度为 `z` 米时，局部点为 `((x+0.5-cx)*z/fx, (y+0.5-cy)*z/fy, z)`，再以相机四元数旋转并加世界位置；也可直接调用 `RgbdFrame.TryUnproject`。反投影应以相机位姿为准；机器人根节点位姿不能替代相机位姿。

本地完整副本的 `ExampleCapture/` 附有一组 Windows Player 实跑快照，可在不启动 Unity 时测试读取、反投影或模型接入；该目录不上传 GitHub。由此，接口验证可以在不启动编辑器的条件下完成，但反投影与像素原点仍必须按上述约定解释。

## 4. 代码入口与验证

本节要回答的是：新增与既有代码分别从哪里进入，手动验收检查什么，自动冒烟验证覆盖到什么程度。

下表列出代码入口及其职责；表中保留入口细节，正文只说明验证含义。

| 入口 | 职责 |
|---|---|
| `Assets/PavilionLab/PavilionDemo.unity` | 唯一入门 Demo 场景，含展馆、Lite3、跟拍相机和控制台。 |
| `Assets/PavilionLab/SemanticLabel.cs` | 类别表、名字规则、实例 ID 与手动覆盖标注。 |
| `Assets/PavilionLab/RgbdCapture.cs` | 同步感知、可见框、像素反投影和可订阅帧数据。 |
| `Assets/PavilionLab/PavilionDemo.cs` | 键盘环境、机载显示、轨迹与 F9 快照；含短程实走验证。 |
| `Assets/PavilionLab/Editor/PavilionLabProject.cs` | 独立 Demo 生成和 Windows Player 构建入口。 |
| `NEXT_AGENT.md` | 交给后续 agent 的完整提示词。 |

手动验收应检查：开场深度与语义画面有效，不出现无效黑屏；转向时 RGB、语义边缘与框一致；走几步后青线增长且不穿过障碍；按 `F9` 检查导出文件；按 `R` 重置位置和青线。`Space` 进入趴下时移动指令不生效。

可选 Windows 自动验收命令见附录 A.2；构建前先替换 Unity 路径，并关闭正在打开此项目的编辑器。构建完成后，用独立输出目录启动短程验证。为避免离屏截图失效，Player 验证需保留图形设备，不应传入 `-nographics`。验证会命令同一 Lite3 接口直行，输出前后两份快照、`result.txt` 和由 Player 离屏渲染的跟拍图 `chase.png`，不从隐藏窗口抓桌面画面。该验证不是自主探索，不代表通用避障或全馆已测试。日常运行不传 `-pavilionSmoke`，使用手动模式。

**本次验收环境中的观察**为：Unity 6000.0.84f1 / Windows x64 / D3D11 构建和实跑通过。Lite3 位移 2.744 m、记录 21 个轨迹点、输出 23 帧；结束样本有 21 个可见框和 82.5% 有效深度像素。逐框核对可见实例像素和坐标，地面反投影高度中位数 0.401 m。外层地面 `SM_ground` 保留一条原资产超长碰撞三角形警告；本次仅验证主廊，未逐键测试键盘和全馆通行。随附预览图由真实跟拍渲染和同步传感器数据拼成，不是隐藏窗口整屏截图。该结果说明短程实走、同步导出和反投影在同一接口上一致；它不说明全馆通行能力，也不说明通用避障已经验证。

## 5. 在线语义地图、前沿探索与文本检索

本节关心三个问题：地图能否只依赖机载观测增量建立；规划能否在未知环境中安全选择前沿；文本检索能否在不使用真值标签的前提下工作。以下分别说明页面分工、地图与规划约束、检索链路和验收结果。

运行后顶部标签栏切换 **MANUAL / MAP / EXPLORE / QUERY**。默认仍为原手动模式；`PavilionDemo.Start` 动态挂载 `PavilionSemanticLab`，无需改场景或重新保存场景。`WASD/QE/Space/R` 和 `F9` 保持可用；`R` 仍只复位机器狗/轨迹到出生点，**不清空已观测地图**；清空地图在 MAP 页 `CLEAR MAP`。

### 5.1 页面功能

本节要回答的是：四个页面各自承担什么职责，哪些显示属于观察证据而不进入机载相机。

下表列出页面分工；正文只说明其相互关系。

| 页面 | 作用 |
|---|---|
| **MANUAL** | 原手动 Demo、RGB/深度/语义三张机载图和可见 GT 框。语义地图位于单独 9 层，不进入机载相机和跟拍相机。 |
| **MAP** | 斜俯视增量彩色体素、观测物体细线框、观测轨迹、机器人三角标记。显示空闲面积、体素数、物体节点、占据/安全格、当前帧 RGB 和实例掩码。 |
| **EXPLORE** | `START / PAUSE / RESUME / STOP + MANUAL`、仿真 ×1/×2/×4、当前 A* 路径、前沿十字、目标环、机器人标记、规划指标与最近日志。 |
| **QUERY** | 输入完整句子或关键词（中英文均可），如 `我想找一把可以坐的椅子`、`桌子在哪里？`、`exhibition stand`；显示 Qwen 改写词、实际发送给 CLIP 的 prompt、Top-K（按相似度取前若干项）、选中物体第一视角裁剪与原始余弦。点击结果行切换选中框。 |

这一分工的直接结果是：MANUAL 保持原始机载视图，MAP 与 EXPLORE 展示建图和规划状态，QUERY 展示检索证据；语义地图位于单独 9 层，因此不会污染机载相机和跟拍相机。

### 5.2 在线地图与规划边界

本节要回答的是：地图如何只依赖观测增量建立，安全通行如何定义，前沿如何选择，遇障后如何停机。

**只输入观测**。建图与规划所依赖的信息被有意限制在机载观测之内。`PavilionSemanticLab` 订阅 `PavilionDemo.FrameReady`，建图/规划只读 `RgbdFrame` 的 RGB、深度、相机位置与四元数、实例/类别掩码；不读取场景渲染器全集、隐藏物体框、完整网格或预生成导航数据。`SemanticIndex` 原有场景标注仅用于仿真真值和实例 ID。这样做的目的，是让地图与规划结果能够由同一份传感器数据复现；边界是，真值标注仍用于离线核对，但不进入建图与规划。

**范围**。仅主廊一段及两侧相邻展台。以出生点 `(47, 0.88, 1)` 为参照，平面范围 x `40.5…60.5 m`、z `-8.5…10.5 m`（80×76 个 0.25 m 栅格）；起点改变时范围相对起点平移。边界外几何和前沿不参与规划；为有限演示，非全馆导航。

**体素**。0.10 m 稀疏体素，即把空间离散成边长 10 cm 的小立方体；深度像素按 3 像素步长反投影，体素中心世界坐标固定，颜色取多次有效观测平均；高度限制 `0.36…3.15 m`，2D 范围外丢弃。每个体素记录最近非零实例 ID 供相似度着色；无实例归属的地面/建筑保持真实 RGB。

**空闲/占据**。使用 0.25 m 栅格。每个深度采样沿相机到命中点的平面射线路径给空闲证据（重复证据封顶）；命中高度位于 `0.46…1.36 m`（机体+脚底高度带）的格子给占据证据。地板约 0.40 m，落在高度带以下；高出地板 0.06 m 以上的矮台阶/展台底座进入低高度带，不因“机身能跨过”而误当空闲。

**安全通行**。A*（一种在栅格上按代价搜索路径的算法）只接受有“空闲证据”且距最近占据格满足 3 格膨胀（膨胀即把障碍周围一定范围标为不可进入；平方半径 10，约 0.75 m 夹持）的格子；在本实现中，未知格不被赋予可通行性，只有在获得空闲证据后才进入候选路径。八邻域，斜走不允许切角。障碍净空不足时宁可走远路或停住。

**前沿**。安全格中与未知格八邻接的格子聚成 8 连通团；忽略边界环与离机器人不足 3 格的同格目标。A* 计算到每个团的最近可达格，取代价最低者；选定后**保持该前沿格**直到抵达、被新观测消除或不可达，避免相邻前沿间来回切换。规划每 0.80 仿真秒刷新。

**执行**。通过 `RobotPlatform.SetControlInput(forward, right, 0)` 执行。为避开四足模型在 ×4 倍速下偏航闭环的极限环，路径跟踪采用平台已文档化的平面平移：目标速度按前进/侧移速度反解为输入，按航点视线简化并夹持。退出探索、切 MANUAL 或按 `STOP + MANUAL` 会 `StopControl()` 并恢复手动输入。未接入 SLAM、里程计优化、成本地图或全局定位。

**遇障**。每 1.5 仿真秒检查位移；有位移指令却低于 0.09 m 时，`StopControl → 避免该目标周围 3×3 格 → 重选其他可达前沿`。连续 3 次停住进入 `BLOCKED`（安全停机，页面提示可手动接管）；无可达前沿则连续确认 3 次后进入 `COMPLETE`。两种状态均以零倍速冻结仿真，接受查询。

**倍速**。`Time.timeScale = 1/2/4` 仅作用于 EXPLORE 行驶期；PAUSE/MAP/QUERY/COMPLETE/BLOCKED 为 0，MANUAL 为 1。`RgbdCapture` 的 5 Hz 调度改为仿真时间 `Time.timeAsDouble`，即 ×4 时仍约每 0.2 仿真秒采样一次（真实帧率跟不上时不补拍旧帧），空间采样与运动速度不因倍速变稀。

**物体节点**。以 `instanceId` 为键跨帧合并，记录首末帧/仿真秒、观测次数、总可见像素、所有有效深度点的世界边界。`bounds` 始终为**已观测点**的 AABB（轴对齐包围盒，即用与坐标轴平行的长方体包住已观测点），不是 Unity 完整物体包围盒。首次/显著更清晰观测更新最佳裁剪；裁剪按掩码保留前景，其余填中性灰（124/126/130），再加约 24% 上下文边距。每次最佳裁剪更新会重新请求 CLIP 图像向量。

综上，地图与规划的可复现性来自“只读机载观测”和“未知格不赋予可通行性”两条约束；其代价是规划范围有限，且障碍净空不足时宁可停住而非尝试穿越。

### 5.3 模型配置、数据边界、检索与适用范围

本节要回答的是：CLIP 与 Qwen 各自做什么、检索链路如何工作、哪些数据不进入排序，以及零样本检索的适用范围。

默认本地模型如下表所列；正文只说明职责边界。

- **CLIP ViT-B/16**（`openai/clip-vit-base-patch16`，`Models/clip-vit-base-patch16`，约 599 MB 权重）：仅编码物体 RGB 裁剪与查询文本。
- **Qwen2.5-0.5B-Instruct**（`Qwen/Qwen2.5-0.5B-Instruct`，`Models/Qwen2.5-0.5B-Instruct`，约 988 MB 权重）：仅将用户查询改写为英文物体词和短 CLIP 描述，不回答查询、不控制机器人。

模型服务为**可选本地 Python 进程**：`Tools/SemanticService/serve.py` 在 `127.0.0.1:8765` 提供 `/health`、`/embed_image`、`/query`。Unity 启动时先检查端口；无服务时才自动用 `python` 启动，并从进程 stdout/stderr 排空日志。服务退出或未安装依赖时，手动、地图和探索仍工作；QUERY 页状态条显示离线原因。无公网推理、API Key 或账号。模型依赖安装、权重下载与手动启动命令见附录 A.3。

命令行/环境覆盖：`-pavilionNoModels` 禁止自动启动；`-pavilionModels <目录>` 或 `PAVILION_MODELS_DIR` 指定权重目录；`-pavilionClipModel` 指定 CLIP 子目录；`-pavilionModelPort` 改端口；`PAVILION_PYTHON` 指定 Python。手动启动的模型服务不随 Unity 退出；Unity 自启进程在 `OnDestroy` 结束。

检索流程与边界按以下顺序展开：

1. Qwen 接收查询文本，按系统提示/少样本示例返回 `{"terms":[...],"captions":[...]}`。输入可为完整问句：本地服务实测 `我想找一把可以坐的椅子` 改写为 `chair`，`这个展馆里哪里有桌子？` 改写为 `table`，`请帮我找一下展台在哪里` 改写为 `exhibition stand`，`有没有红色的椅子？` 改写为 `chair / red chair`。Qwen 仅做检索词汇改写，不负责回答物品位置；位置由地图选中节点和 3D 框给出。服务同时返回 `rawResponse` 和是否使用 LLM，便于核查。
2. CLIP 仅编码上述 prompts；Unity 用局部服务回传的 512 维归一化向量，对**已建立且有 `crop` 的物体节点**存有的图像向量计算余弦；取每物体在所有 prompts 上的最大余弦。余弦相似度这里只表示向量方向接近程度，不是概率。**真值 `groundTruthLabel` 仅用于界面显示/离线核对，不进入 Qwen、CLIP、embedding 或排序。**
3. `similarity` 为原始余弦，不是概率。显示色范围固定为**低 0.18 → 高 0.28**（蓝→青→黄），高于 **0.23** 才进入 Top-K；低于阈值显示 `NO RESULT` 及最佳余弦。阈值/颜色范围为 `PavilionSemanticLab` 内常量，已按实际 B/16 分布调整，不应将颜色视为校准置信度。
4. 点云中属于有向量实例的体素按该实例显示色重着色，无向量实例/背景降为灰蓝；物体框同理。选中物体另加米白描边。结果行按余弦降序，最多显示 7 行，点击切换斜俯视选中框和右侧裁剪证据。
5. 适用范围与边界条件：合成展馆裁剪分辨率低、纹理简单、同类物体外观相近；零样本 CLIP 的 Top-1 会受真值标注噪声影响（如部分“table”外观也像展台），低分/混类结果应视为模型原样输出，未做人工重排或真值过滤。仅支持已实例化类别；植物/花饰在现有实例索引中为 `Unknown`，不保证“植物”查询有结果。

因此，检索链路能够在不使用真值标签排序的前提下给出可核查的 Top-K 与余弦读数；但其结论应限定为“零样本模型原样输出”，而非可靠的实例分类或位置问答。

### 5.4 F9 附加导出

本节要回答的是：F9 在原有导出之外增加了哪些语义文件，哪些字段可用于复算。

原 `rgb.png`、`semantic.png`、`depth_preview.png`、`depth_mm.u16`、`instances.u16`、`classes.u8`、`frame.json`、`trajectory.csv` 格式不变。F9 和 MAP 页 `EXPORT F9` 额外写入下表文件；表中保留字段细节，正文只说明其用途。

| 文件 | 内容 |
|---|---|
| `semantic_map.json` | 体素/栅格规格、范围、帧数、空闲面积、占据格数、体素数、每个节点真值标签/观测数/AABB/是否已有 CLIP 向量/上次查询余弦。 |
| `occupancy.u8` | 80×76 行优先（先 z 后 x），0 未知、1 空闲、2 占据；与 `semantic_map.json` 的 scope 对应。安全格/膨胀未写入，可用相同规则复算。 |
| `semantic_objects/object_<id>.png` | 每个观测物体最后一次最佳裁剪（顶行在前，前景原 RGB、灰背景）。不含相机位姿或场景对象引用。 |
| `semantic_query.json` | 最近查询的原文、Qwen terms/prompts、阈值、matched/embedded 数、Top-12 余弦及是否过阈值。 |

这些附加导出使地图、占据栅格、物体裁剪和查询统计可以在不启动 Unity 的条件下复核；其中 `occupancy.u8` 未写入安全格/膨胀，需要按 5.2 的相同规则复算。

### 5.5 自动验收入口

本节要回答的是：自动验收如何串起探索、嵌入、查询和导出，哪些状态会被锁住以避免无人值守误点。

构建与自动验收命令见附录 A.4；构建前先关闭已打开该工程的 Unity 编辑器。默认手动冒烟测试与原 README 第 4 节相同。语义自动实跑使用窗口模式；`-batchmode` 下截图为无效黑图，不能作为画面证据。

`-pavilionAuto` 不是正常入口，仅把 UI 按钮相同的 `StartExploration/SetSpeed/SetMode/RunQuery` 调用串起来，不读取场景对象。它先在 ×4 下运行前沿探索直到 `COMPLETE` 或 `BLOCKED`（安全停机也判作探索结束，`result.txt` 记录实际 phase），再等待全部物体嵌入，实际查询 `椅子`、`table`、`exhibition stand`，最后回 MANUAL 并按一次导出。写入 `02_explore_running.png`、`03_explore_finished.png`、`01_map.png`、`04_query_*.png`、`05_manual_preserved.png`、`result.txt`。自动运行期间 UI 标签/停止/倍速按钮和 `R` 被锁住，避免无人值守误点打断；正常启动不锁。

这一入口的意义在于把“探索结束状态—物体嵌入—实际查询—手动回归—导出”放在同一条可复现链路中；其边界是，安全停机也会被记录为探索结束，因此 `result.txt` 中的 phase 需要与日志一起解释。

### 5.6 本次验收环境中的观察（2026-12-22）

本节要回答的是：本次运行实际观察到了什么，这些读数说明什么，又不能说明什么。

**最终窗口实跑**（`final_result.txt`，Unity 6000.6.9f1 / Windows x64 / D3D11，1440×900，RTX 5060 Laptop CUDA）：原 `result.txt` 记为 `PASS exploration=Blocked frames=625 voxels=25049 objects=34 embedded=34 matched=17 query="display stand" timeScale=1`。按观察—解释—意义表述，本次运行在 ×4 仿真速度下完成主廊与两侧展台建图，结束时观测空闲面积 **166.5 m²**、占据格 384，34 个物体节点均获得 CLIP 向量；机器狗进入 `(58.48, −5.55) m` 附近狭窄展台区域后连续三次低位移，系统按设计停止控制并进入 `BLOCKED`，未继续尝试穿越。该结果说明遇障安全停机制生效；它不代表全馆通行能力，也不代表通用避障已经验证。结果摘要见同目录 `final_result.txt`；完整日志及原始 F9 导出仅保留在本地被忽略的 `../Verification/final/`。

**同版本另一次实跑**（`complete_run_result.txt`）：探索进入 `COMPLETE · no reachable observed frontier`，记录 **601 帧、25,839 体素、35 个物体节点且全部已嵌入 CLIP**。该次运行在收紧匹配阈值之前，查询面板 matched 数（24/21/25）属于旧 0.21 阈值；最终阈值/查询统计以 `final_result.txt` 及 `final_semantic_query.json` 为准。该结果证明规划器在另一条实际路径上也能穷尽可达前沿，而 `final` 的 `BLOCKED` 为设计要求的安全停。

**最终查询**（同一份 `final` 地图，阈值 0.23，颜色范围 0.18→0.28）：

- `椅子` → Qwen `terms=["chair"]` → 9 个过阈值；Top-3 为 `#323 chair 0.285`、`#322 chair 0.275`、`#228 stand / display 0.248`（同类多实例同时返回，前两名均为椅子）。
- `table` → 4 个过阈值；Top-3 为 `#316 table 0.271`、`#457 stand / display 0.244`、`#323 chair 0.243`。
- `display stand` → Qwen `terms=["exhibition stand","display stand"]`，3 prompts → 17 个过阈值；Top-3 为 `#457 stand / display 0.270`、`#316 table 0.260`、`#228 stand / display 0.256`。Top-1 均为仿真真值对应类别的观测节点；低分候选仍可能混入外观相近的展台/桌类，详见 5.3 限制。

这些查询读数说明，在本次 `final` 地图和 0.23 阈值下，Top-1 与仿真真值对应类别一致，且同类多实例能够同时返回；它们不说明零样本 CLIP 在所有查询上都可靠，低分候选的混类仍需按 5.3 的适用范围解释。

**手动回归**：`smoke_result.txt` 为 `PASS displacement=2.745m trajectory=21 frames=23 boxes=21 validDepth=47561 chaseRender=True`（与迁移基线的位移/轨迹点/帧数一致，可见框数随随机步行瞬时姿态为 20–21）。原 `-pavilionSmoke` 仍通过；进入 MANUAL 后跟拍与机载 RGB 不再被 9 层语义叠层污染。

**冷启动联调**（`autostart_result.txt`）：停止外部模型服务后启动构建好的 Player；其成功自启 `StreamingAssets/SemanticService/serve.py`，日志显示 `clip-vit-base-patch16 + Qwen2.5-0.5B-Instruct on cuda` 就绪，实跑 `PASS exploration=Blocked frames=650 voxels=25664 objects=38 embedded=38 matched=17`，并在 Player 退出后结束自启 Python 进程（8765 端口不再响应）。该次另一路径的 `display stand` Top-1 为 `#229 table`（外观近似导致的排序偏差），再次说明零样本 CLIP 排序不是可靠的实例分类器；检索数字以 `final` 的三次查询为主。

**真实截图与报告附件**：关键截图、结果摘要和最终语义/查询 JSON 已归档到本目录（不忽略），完整清单与来源见 [README.md](README.md)。包括 `01_map.png`、`03_explore_finished.png`、`04_query_chair_zh.png`、`04_query_table.png`、`04_query_display_stand.png`、`05_manual_preserved.png`，以及 `COMPLETE` 状态的 `complete_run_03_explore_finished.png`。完整 F9 原始导出（含 `rgb.png`、深度、实例、轨迹等）仍只保留在本地被忽略的 `../Verification/final/f9_capture/`；摘要文件 `final_semantic_map.json`、`final_semantic_query.json` 已在本目录。

![斜俯视彩色体素地图与观测物体框](01_map.png)

![前沿探索结束画面](03_explore_finished.png)

![中文“椅子”查询的 Top-K、相似度着色与裁剪证据](04_query_chair_zh.png)

![display stand 查询结果](04_query_display_stand.png)

![另一次运行达到 COMPLETE](complete_run_03_explore_finished.png)

综上，本次验收的结论应限定为：在给定范围、给定模型与给定阈值下，在线建图、前沿探索、安全停机、手动回归、冷启动模型服务和三次查询均产生了可核查的读数；它不构成全馆通行、通用避障或可靠实例分类的结论。

---

## 附录 A：复现命令

### A.1 从 GitHub 克隆后导入展馆素材

从 GitHub 克隆后，须先关闭 Unity，再从具有相应使用许可的 SmartCity2026 副本导入素材：

```powershell
.\Tools\Import-PavilionAssets.ps1 -SmartCityProject 'D:\Project\SmartCity2026\UnityProject'
```

脚本只读取来源工程，保留已有本地资源和 Unity `.meta`。安装对应 Unity 版本后，使用 **Pavilion Lab → Open Demo** 从准备好的展馆场景生成 Demo。没有包含已导入展馆和 Lite3 的合法副本时，克隆源码不等同于可直接运行的完整工程。

### A.2 可选 Windows 自动验收与短程冒烟

PowerShell，先替换 Unity 路径；关闭正在打开此项目的编辑器：

```powershell
$project = (Get-Location).Path
$unity = 'C:\path\to\6000.0.84f1\Editor\Unity.exe'
$env:PAVILION_BUILD_OUTPUT = Join-Path $project 'Builds\Windows'
& $unity -batchmode -nographics -quit -projectPath "$project" `
  -executeMethod PavilionLab.Editor.PavilionLabProject.BuildWindows `
  -logFile "$project\unity-build.log"
```

构建完成后，用独立输出目录启动短程验证。为避免离屏截图失效，Player 验证需保留图形设备，不应传入 `-nographics`：

```powershell
$smoke = Join-Path $env:PAVILION_BUILD_OUTPUT 'Smoke'
& "$env:PAVILION_BUILD_OUTPUT\PavilionLab.exe" -batchmode -force-d3d11 `
  -screen-width 1440 -screen-height 900 -pavilionSmoke "$smoke" `
  -logFile "$env:PAVILION_BUILD_OUTPUT\player.log"
```

验证会命令同一 Lite3 接口直行，输出前后两份快照、`result.txt` 和由 Player 离屏渲染的跟拍图 `chase.png`，不从隐藏窗口抓桌面画面。该验证不是自主探索，不代表通用避障或全馆已测试。日常运行不传 `-pavilionSmoke`，使用手动模式。

### A.3 模型依赖、权重与本地服务

```powershell
# 一次性安装 Python 依赖（本机已有可通过；Python 3.10+）
python -m pip install -r .\Tools\SemanticService\requirements.txt
# 可选：重新下载/迁移权重。若直连不可用，先设置可用的 HF_ENDPOINT 镜像。
python .\Tools\SemanticService\download_models.py
# 也可手动起服务；Unity 检测到已运行的 8765 服务不会重复启动
.\Tools\Start-SemanticService.ps1
```

模型服务为可选本地 Python 进程：`Tools/SemanticService/serve.py` 在 `127.0.0.1:8765` 提供 `/health`、`/embed_image`、`/query`。Unity 启动时先检查端口；无服务时才自动用 `python` 启动，并从进程 stdout/stderr 排空日志。服务退出或未安装依赖时，手动、地图和探索仍工作；QUERY 页状态条显示离线原因。无公网推理、API Key 或账号。手动启动的模型服务不随 Unity 退出；Unity 自启进程在 `OnDestroy` 结束。

命令行/环境覆盖：`-pavilionNoModels` 禁止自动启动；`-pavilionModels <目录>` 或 `PAVILION_MODELS_DIR` 指定权重目录；`-pavilionClipModel` 指定 CLIP 子目录；`-pavilionModelPort` 改端口；`PAVILION_PYTHON` 指定 Python。

### A.4 语义自动验收构建与运行

构建（先关闭已打开该工程的 Unity 编辑器）：

```powershell
$project = (Get-Location).Path
$env:PAVILION_BUILD_OUTPUT = Join-Path $project 'Builds\Windows'
& 'F:\Unity\Editor\Unity.exe' -batchmode -nographics -quit -projectPath $project `
  -executeMethod PavilionLab.Editor.PavilionLabProject.BuildWindows -logFile "$project\Logs\build-windows.log"
```

默认手动冒烟测试与原 README 第 4 节相同。语义自动实跑使用窗口模式；`-batchmode` 下截图为无效黑图，不能作为画面证据：

```powershell
$out = Join-Path $project 'Verification\auto'
& "$project\Builds\Windows\PavilionLab.exe" -screen-fullscreen 0 -screen-width 1440 -screen-height 900 `
  -force-d3d11 -pavilionAuto $out -logFile "$out\player.log"
```

`-pavilionAuto` 不是正常入口，仅把 UI 按钮相同的 `StartExploration/SetSpeed/SetMode/RunQuery` 调用串起来，不读取场景对象。它先在 ×4 下运行前沿探索直到 `COMPLETE` 或 `BLOCKED`（安全停机也判作探索结束，`result.txt` 记录实际 phase），再等待全部物体嵌入，实际查询 `椅子`、`table`、`exhibition stand`，最后回 MANUAL 并按一次导出。写入 `02_explore_running.png`、`03_explore_finished.png`、`01_map.png`、`04_query_*.png`、`05_manual_preserved.png`、`result.txt`。自动运行期间 UI 标签/停止/倍速按钮和 `R` 被锁住，避免无人值守误点打断；正常启动不锁。
