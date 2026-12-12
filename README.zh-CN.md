# <img src="docs/assets/app-icon.png" width="48" height="48" alt="钴蓝色三层叠板工作台图标"> 自动化工程工作台（适用于 TIA Portal）

[English](README.md) · [新手使用指南](docs/getting-started/beginners.zh-CN.md) · [中文任务指南](docs/guides/task-guide.zh-CN.md) · [文档目录](docs/README.md) · [下载交付包](https://github.com/asckye/automation-engineering-workbench/releases)

面向 Siemens TIA Portal Openness 的 **Windows 桌面工作台与 MCP 服务**，精确覆盖 **V14 SP1、V15.1 及 V16–V21** 共八个版本。无论你只是接手陌生老工程查故障、核对 IO 点表，还是结合 AI 编程助手批量生成程序、做免硬件虚拟调试或跨代技改迁移，都可以在同一套默认受工作台人工审批与哈希链审计保护的环境中完成。

> [!NOTE]
> **名称与版本说明**：原名 **TIA Portal Openness MCP**。可执行文件 `TiaOpenness.exe`、Claude Code 插件 ID `tia-portal-openness-mcp` 和 MCP 服务名 `tia-portal` 保持不变以兼容已有配置，旧仓库链接由 GitHub 自动重定向。本页对应 4.x 源码（当前版本：[v4.4.5](docs/releases/v4.4.5.md)，GitHub **Latest**）。3.3 更新器不推送 4.x，请按[从 3.3 迁移到 4.0](docs/guides/migrate-3.3-to-4.0.md)并排安装；已下载发布包以包内文档为准。

![AI MCP 客户端与工作台项目页共享 FoundationHost 会话，由匹配版本的隔离 PLC worker 操作 TIA Portal](docs/assets/architecture.zh-CN.svg)

## 能帮你解决哪些真实工程问题

- **接手陌生工程与现场排障**
  - **离线程序关系与因果分析（不调用 TIA）**：索引导出的 SimaticML XML 与 V20/V21 `SIMATIC SD`（`.s7dcl`），按网络号（`.s7dcl` 另给文件行号）查询调用链、读写点、信号追踪（`trace`）、改动影响面（`impact`）、孤儿定义与只读无源信号。
  - **可交付的硬件 IO 对账表**：自动对齐机架槽位、模块订货号与 PLC 变量表，直接导出 Excel 点表及“地址冲突、有变量无硬件、有硬件无变量”三份核查清单。
  - **可读化梯形图**：将 LAD/FBD 网络解读为可读的逻辑表达式（需连接打开的工程），支持静态梯形图渲染与块结构可视化差异对比。
  - **在线与仿真互锁诊断**：支持从运行中的 PLCSIM Advanced 实例按符号读取写入者的门控条件（含优化 DB 成员，块内 `#` 局部变量不解析）排查“为什么没有输出”，无需接触实体 PLC。
- **批量开发与工业级静态防错**
  - **全品类工程读写**：覆盖 PLC 程序块（SCL、LAD、FBD、DB、UDT、软件单元）、监控表与强制表、经典 HMI 与 WinCC Unified、硬件与子网、项目库与全局库、Git / VCI 工作流，支持目录级批量导入（预览后按批准顺序执行，`PlanArtifactImportOrder` 可按声明的依赖排序），编译另行执行。
  - **工业语义隐患审查**：开启 `semanticRules` 后，在博途常规编译之外离线揪出 `Temp` 临时区误放定时器/边沿实例、同一输出多线圈覆盖、主循环 OB 与循环中断 OB 共写同一点、`CASE` 顺控死状态等高频现场事故隐患。
- **免硬件闭环虚拟调试与测试报告**
  - **内置轻量被控对象模型（`plantModel`）**：PLCSIM Advanced 测试场景可直接模拟接触器/阀门数字反馈、单或双限位气缸行程、一阶惯性/积分过程量及标准 PROFIdrive 驱动握手，支持运行中动态注入与清除故障。
  - **单周期级录波与验收报告**：支持按扫描周期推进、条件等待（`waitUntil`）与单步模式下的逐周期变化差分录波（连维持 1 个周期的瞬态脉冲也能捕获），可导出 JUnit 与 FAT / SAT 测试报告。
- **跨代技改迁移与上位机对接工具箱**
  - **标准 DB 偏移地址计算**：按 S7 非优化对齐规则离线算出标准访问全局 DB 与嵌套 UDT 成员的字节与位偏移（LInt、LReal、DT 等 64 位类型暂不计算），生成上位机 / MES / 第三方触摸屏通信点表。
  - **老项目升级辅助**：离线拆解 S7-300/400 `STL/AWL` 控制流与寄存器寻址风险；自动提示 WinCC Unified JavaScript 脚本中残留的经典 VBS 写法。

## 五道工控安全护栏

1. **写前只读预检与人工逐笔审批**：所有写操作与在线写操作默认先执行只读预览预检，再进入工作台审批队列；批准后派发，决策全程记入 `data/logs/audit` 哈希链审计日志。
2. **覆盖前防并发踩踏**：PLC 块、UDT 与变量表在覆盖导入前自动复核目标自预览以来是否被他人或界面改动，发生变化立即拒绝写入（`PLAN_STALE`）。²
3. **密码不经过大模型**：在支持的凭据参数中填写 `workbench:<名称>` 引用，真实密码在工作台审批卡本机输入并在派发时替换，不经过 AI 客户端，日志只记录引用。
4. **六阶段透明执行结论**：覆盖 300 余个写工具的 `meta.stages` 明确区分“写入、读回、编译、保存、下载、运行行为”各阶段真实完成状态；结果未知的写入（`OUTCOME_UNKNOWN`）绝不自动重发，重试前请先核对目标状态。
5. **实体 PLC 强隔离**：在线写入必须给出明确的 IPv4 地址（可配置 IPv4 白名单限制），即使关闭写入审批仍须工作台人工批准；下载到真实 PLC 还须显式确认物理目标。¹

¹ `RunPlcCompanionTool` 运行自行选择主机的第三方工具；它始终需要工作台审批，配置在线目标白名单时被拒绝。

² `SeedProjectFromReference` 在 `overwrite=true` 时暂不复核被替换的 PLC 类型和块的状态；其计划哈希只覆盖参数、参考文件和绑定的工程。

## 桌面工作台与快速开始

单一中英双语桌面窗口（`TiaOpenness.exe`）提供 **项目**（含程序块与版本控制）、**协作**（待批请求与 AI 调用记录）、**MCP**、**客户端**、**检查**、**审计**、**日志** 七个活动页及 **设置** 面板。工程师既可附着 AI 正在使用的共享会话协同把关，也可不启动任何 AI 客户端独立操作工程。

> [!IMPORTANT]
> 从 [Releases](https://github.com/asckye/automation-engineering-workbench/releases) 下载交付 ZIP 及其 `.sha256` 校验文件，完整解压到较短的固定本地目录。试用预发布版请选择标有 **Pre-release** 的条目；正式版位于 **Latest** 下，文件名为 `TIA_MCP_v<版本>_<日期>.zip`（如 `TIA_MCP_v4.4.5_<日期>.zip`）。GitHub 自动生成的 `Source code` 压缩包不含运行二进制。可执行文件尚未代码签名，首次启动时 Windows SmartScreen 可能提示警告。

4.x 交付包不携带西门子 TIA Portal 程序集，运行时从本机已安装的 TIA Openness 目录加载；3.x 历史发布附件保持原样。交付包内含运行程序、用户文档、工程模板、Claude Code 插件与生态资源；源码、构建脚本与门禁工具保留在本仓库。

1. **接入 AI 编程助手**：运行 `TiaOpenness.exe`，先在 **检查** 页确认 Openness 环境就绪，再在 **MCP** 页选择本机 TIA 版本及连接拓扑（**同一台电脑** 或 **虚拟机 ↔ 宿主机**），随后在 **客户端** 页一键写入并备份 Claude Code、Codex、Gemini CLI、Cursor、VS Code Copilot、OpenCode (DeepSeek / GLM / Grok)、Qwen、Kimi 或 Yuanbao 配置，重启客户端开启新会话。详见[配置指南](docs/getting-started/configuration.md)与 [Claude Code 插件安装](docs/getting-started/plugin.md)。
2. **在工作台直接操作工程**：打开 **项目** 页，连接前在顶部选择匹配的 TIA 版本，绑定已打开的工程与目标 PLC，即可在同一受控会话中浏览对象、导入导出、编译和保存。常用提示词模板见[中文任务指南](docs/guides/task-guide.zh-CN.md)。
3. **无 TIA 环境离线体验**：在解压根目录执行 `TiaOpenness.exe --mock --lang zh`，体验调用记录、环境检查、审计与日志界面，结果为模拟数据；项目、MCP、客户端和设置在演示模式下不可用。

首次上手建议阅读[新手使用指南](docs/getting-started/beginners.zh-CN.md)完成用户组配置、虚拟机路径核对与首个 SCL 导入练习；参与真机测试反馈请参照[预发布真机验证清单](docs/guides/beta-tester-checklist.md)。虚拟机通过本地 stdio 中继连接宿主机上免密钥的 HTTP 端点，任何能访问该端点的设备都能调用工具，请仅在可信局域网或仅主机（Host-Only）虚拟网络中启用。

## 支持版本与工具目录

<!-- generated:tool-counts:begin -->
由 `generate-tool-counts` 从 `manifest/version-tools.json` 和 `ToolProfiles.resx` 生成。以运行时 `tools/list` 为准。

| TIA 版本 | 注册工具数 | lite 档 |
|---|---:|---:|
| V14 SP1 | 288 | 93 |
| V15.1 | 329 | 96 |
| V16 | 355 | 96 |
| V17 | 378 | 96 |
| V18 | 403 | 98 |
| V19 | 479 | 98 |
| V20 | 500 | 101 |
| V21 | 519 | 104 |
<!-- generated:tool-counts:end -->

<!-- generated:real-machine-status:begin -->
### 真机记录覆盖 3226/3251 个已注册的工具与版本组合

| TIA 版本 | 注册工具 | 调用西门子 API | 有实机记录 | 全部成功 | 有失败 | 最近候选提交 | 运行日期（UTC） |
|---|---:|---:|---:|---:|---:|---|---|
| V14 SP1 | 288 | 192 | 286 | 170 | 3 | 039436e3 | 2026-11-26 |
| V15.1 | 329 | 233 | 326 | 197 | 4 | 039436e3 | 2026-11-26 |
| V16 | 355 | 259 | 350 | 206 | 37 | 039436e3 | 2026-11-26 |
| V17 | 378 | 281 | 374 | 221 | 26 | 039436e3 | 2026-11-26 |
| V18 | 403 | 305 | 398 | 227 | 32 | 039436e3 | 2026-11-26 |
| V19 | 479 | 373 | 476 | 293 | 35 | 039436e3 | 2026-11-26 |
| V20 | 500 | 384 | 497 | 295 | 58 | 039436e3 | 2026-11-26 |
| V21 | 519 | 397 | 519 | 316 | 67 | 5fbf8d0c | 2026-12-04 |

部分记录来自较早的候选版本，在完整表中以 ᵒ 标出。

[查看每个工具的真机记录](docs/reference/real-machine-status.md)
<!-- generated:real-machine-status:end -->

- **精简上下文与按需发现**：八个版本默认提供 93–104 个高频工具（`lite` 档），大幅节省模型上下文开销；其余工具通过 `FindTools` 按需检索并用 `CallTool` 调用，也可通过 `--profile full` 全量开启。调用不熟悉的操作前，使用 `GetToolUsage(toolName, operation)` 获取对应版本的参数说明、完整编程示例（`language` / `exampleId`）和返回解释。
- **八版统一宿主与会话隔离 worker**：根启动器为 `TiaOpenness.exe`，八版宿主入口为 `runtime/v<发布键>/TiaMcp.FoundationHost.exe --release-key <发布键>`；每个 MCP 会话启动独立的 `.NET Framework 4.8` 版本匹配 `PLC worker` 执行官方 Openness SDK 调用，按会话和版本隔离。注意 V14 SP1、V15.1 不等同于原版 V14、V15。详见[逐版本工具说明](docs/reference/version-tools.md)、[已接入生态工具](docs/reference/ecosystem-tools.md)与[安全标准与威胁模型](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/security.md)。

## 环境要求与验收边界

- **运行环境**：需本机独立安装对应版本的 TIA Portal、Openness 组件及许可证，并将当前 Windows 账户加入 `Siemens TIA Openness` 用户组。工作台与宿主所需的 .NET 10 运行时已随包附带（`runtime/dotnet`）；桥接进程与 PLC worker 使用系统自带的 .NET Framework 4.8（Windows 10 1903 及以上）。目录约定见[运行时布局](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/design.md#3-运行时布局)。
- **验证透明度**：八版编译、契约、XSD 与离线测试同真实 TIA Portal 工程验收严格分开记录；未在真机台账中验证的新增能力保持标注 **NOT RUN**。构建或离线检查通过不代表在所有 CPU 型号、固件及补丁级别上均已完成真机验证，边界说明见[能力与验收说明](docs/reference/capabilities.md)。

## 开发和维护

仓库仅维护 `master` 分支，运行二进制通过 GitHub Releases 分发而不纳入 Git 跟踪。配置好文档规定的官方 SDK 目录与固定版本伴随 Python 环境后，可在干净工作树根目录按 `Version.props` 当前版本（`4.4.5`）构建并打包全部八个版本：

```powershell
dotnet run --project build-tools/release -- prepare -Version 4.4.5 -BuildOnly -PublicApiRoot <SDK-root> -Python <python.exe>
```

`-BuildOnly` 仅编译并生成八版交付目录，不执行完整发布门禁，也不封存正式候选包。

[构建与验证](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/manuals/validation.md) · [发布流程](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/manuals/release.md) · [开发进度](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/plan/progress.md) · [变更记录](CHANGELOG.md) · [第三方许可证](docs/licenses/THIRD-PARTY-NOTICES.md)

## 来源、许可证和商标

自动化工程工作台最初派生自 MIT 许可的 [bulaofen0036-coder/TIA_Portal_Openness_MCP](https://github.com/bulaofen0036-coder/TIA_Portal_Openness_MCP)，现由 asckye 独立设计与开发。原始版权声明保留在 [LICENSE](LICENSE)，来源记录见 [NOTICE](NOTICE.md)。

TIA Portal、SIMATIC、STEP 7、WinCC 和 Openness 是 Siemens AG 的商标；本项目与 Siemens 无关联，也未获得 Siemens 的认可或背书。
