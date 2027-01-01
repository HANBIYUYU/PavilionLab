# report 附件索引

本目录是随源码提交的报告附件，**不被 `.gitignore` 忽略**。完整版报告见 [report.md](report.md)，项目根目录的 [README.md](../README.md) 是摘要版。

## 已归档的截图

全部是 1440×900 的真实 Player 窗口运行截图，不是示意图或拼接图。

| 文件 | 内容 | 原始位置（本地） |
|---|---|---|
| [scene_unity_editor_overview.png](scene_unity_editor_overview.png) | Unity 6.6 编辑器中的会展馆场景与 Lite3 基础环境总览（Hierarchy、Inspector、Scene、Game） | 课程报告需求分析配图；Unity 编辑器实拍 |
| [scene_unity_scene_topdown.png](scene_unity_scene_topdown.png) | Unity Scene 视图下中央主廊与两侧展台的俯视总览 | 课程报告需求分析配图；Unity 编辑器实拍 |
| [01_map.png](01_map.png) | 斜俯视彩色体素地图、观测物体框、轨迹与地图指标 | `Verification/final/01_map.png` |
| [03_explore_finished.png](03_explore_finished.png) | 最终一次探索结束：`BLOCKED` 安全停机、点云与右侧日志 | `Verification/final/03_explore_finished.png` |
| [04_query_chair_zh.png](04_query_chair_zh.png) | 中文“椅子”查询：Top-K 多实例、蓝→黄着色、裁剪证据 | `Verification/final/04_query_chair_zh.png` |
| [04_query_table.png](04_query_table.png) | `table` 查询，Top-1 `#316 table` | `Verification/final/04_query_table.png` |
| [04_query_display_stand.png](04_query_display_stand.png) | `display stand` 查询，Top-1 `#457 stand / display` | `Verification/final/04_query_display_stand.png` |
| [05_manual_preserved.png](05_manual_preserved.png) | 回 MANUAL 后的跟拍画面与原传感器控制台，无语义叠层污染 | `Verification/final/05_manual_preserved.png` |
| [complete_run_03_explore_finished.png](complete_run_03_explore_finished.png) | 另一次运行达到 `COMPLETE · no reachable observed frontier` 的画面 | `Verification/complete-run/03_explore_finished.png` |

## 已归档的结果摘要

| 文件 | 对应验收 |
|---|---|
| [final_result.txt](final_result.txt) | 最终一次窗口实跑：`PASS exploration=Blocked frames=625 voxels=25049 objects=34 embedded=34 matched=17` |
| [complete_run_result.txt](complete_run_result.txt) | 独立运行：`PASS exploration=Complete frames=601 voxels=25839 objects=35 embedded=35`（查询阈值仍是旧 0.21） |
| [autostart_result.txt](autostart_result.txt) | 停掉外部服务后由 Player 自启模型服务的冷启动联调；该次 `Blocked` 且 Top-1 排序有误，已作为限制证据保留 |
| [smoke_result.txt](smoke_result.txt) | 原手动模式 `-pavilionSmoke` 回归通过 |
| [final_semantic_map.json](final_semantic_map.json) | 最终 F9 导出中的语义地图摘要（25,049 个体素、34 个对象） |
| [final_semantic_query.json](final_semantic_query.json) | 最终 F9 导出中最后一次 `display stand` 查询的阈值与命中列表 |

## 哪些被引用的资源仍被忽略

`.gitignore` 有意排除下列内容，只保留在本地，不随本目录提交：

| 被忽略的路径 | 被文档引用的方式 | 为什么不复制 |
|---|---|---|
| `Verification/final/`、`Verification/complete-run/`、`Verification/autostart/`、`Verification/smoke/` | 完整玩家日志、F9 原始导出、全部 34 个物体裁剪、冒烟输出 | 体积和数量都超过报告需要；本目录只选关键截图、结果摘要与两份 JSON |
| `Verification/final/f9_capture/`、`Verification/autostart/f9_capture/` | 完整 F9 原格式（`rgb.png`、`depth_mm.u16`、`instances.u16`、`trajectory.csv` 等） | 可由报告中的 `-pavilionAuto` 命令重新生成；`final_semantic_map.json` 和 `final_semantic_query.json` 已复制摘要 |
| `Builds/` | 可执行文件 `Builds/Windows/PavilionLab.exe` 及约 2.1 GB 构建产物 | 太大，不放进 Git；按报告附录构建或本地运行 |
| `Models/` | `Models/clip-vit-base-patch16/` 与 `Models/Qwen2.5-0.5B-Instruct/` 共约 1.5 GB 权重 | 太大且可从公开仓库重新下载；运行 `Tools/SemanticService/download_models.py` |
| `ExampleCapture/` | 原手动 Demo 的一组实跑快照（报告第 4 节提到） | 属于本地完整副本的既有样本，按原始约定不上传 GitHub |
| `Assets/PavilionLab/PavilionDemo.unity`、`Assets/SceneCandidates/`、`Assets/Lite3RobotModule/` | Unity 场景、供应商展馆和机器人模块 | 原有第三方授权素材，本来就不纳入源码仓库；按附录 A.1 从本地合法副本导入 |

`report/` 目录本身没有任何忽略规则；可用 `git check-ignore -v report/01_map.png` 验证没有输出。报告中的相对链接以此目录（或上一级 `README.md`）为基准填写。
