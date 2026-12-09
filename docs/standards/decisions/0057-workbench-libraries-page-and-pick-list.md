# 0057 工作台组件库页与库块待用清单

- 状态：已采纳
- 日期：2026-12-08
- 决策者：维护者（2026-12-05 批准 4.3 交接授权 4：第 8 页组件库、`@lib:` 待用清单、项目块存入外挂库；2026-12-08 细化待用清单跨进程持久化、存入外挂库复用提炼打包逻辑、空库演示组件包，并按主导代理建议采纳设计计划的 9 项决定）
- 置信度：中
- 相关：部分取代 [ADR 0036](0036-workbench-final-ide-layout.md) 第 2 条“七个活动页”；沿用 [ADR 0028](0028-workbench-visual-design-eplanmcp.md) 的快捷键与视觉顺序一致、设置固定在底部；受 [ADR 0056](0056-architecture-blueprint-refactor.md) 红线约束（线格式与契约不变）；[ADR 0047](0047-workbench-control-channel.md) 的工作台控制通道；[ADR 0049](0049-standard-packages-and-machine-description.md) 的标准包；[工作台界面规范](../ui.md) §3.2 与 NAV-01

## 背景

外挂组件库（第 1、2 批）已能导入、检索、启停和从导出提炼，但工作台没有浏览入口，人也无法把“这几个库块优先用”告诉 AI。外部 AI 客户端常以独立的 stdio 子进程启动 FoundationHost，不与工作台共享内存，所以待用清单不能只存在工作台进程里。控制管道的 `WorkbenchPage` 枚举是封闭的线格式，MCP 与客户端两页早已只供人导航、不在枚举中。

## 决定

1. 新增一级页面“组件库”（`Libraries`），Ctrl+8，位于活动栏第 8 位（日志之后）。设置移到第 9 位，仍固定在底部，Ctrl+, 不变。NAV-01 的“一级页面不超过 8 个”不计设置，与 ADR 0028 一致。
2. 组件库页只供人导航，不加入 `WorkbenchPage` 枚举。控制协议保持版本 1，`ShowWorkbenchPage` 与八版契约基线不变；操作员停在组件库页时控制快照的 `page` 为空，与 MCP、客户端两页相同。AI 通过 `ListStandardPackages` 读取组件库。以后若要让 AI 导航到此页，须另写 ADR、升级协议版本并重新捕获契约。
3. 浏览在工作台进程内读取包仓库，无需会话或 TIA。启停组件库经操作员 MCP 会话调用 `ManageStandardPackage`（预览、计划哈希、审批与审计照常）；没有会话或该工具时开关禁用并说明原因。
4. 待用清单保存在 `<data>/standards/library-state.json`，格式升到 `schemaVersion: 2`，新增 `pending` 数组；清单为空时仍写出与第 1 版逐字节相同的文件。`pending` 中的引用互不重复、保持加入顺序、最多 16 条，每条形如 `lib:<包 id>/<块名>`，不超过 256 个 UTF-8 字节；整个状态文件读取前不得超过 64 KiB。违规文件按现有“格式错误”路径处理，恢复时丢弃待用清单。只有工作台在现有跨进程锁 `WithLibraryStateLock` 内写入；所有既有写入方（启停、发布、恢复）保留 `pending`。
5. 每个 FoundationHost 进程（stdio 与 HTTP）在每次 `GetSessionState` 时重新读取状态文件，只把属于当前已启用组件库的引用放进 `data.libraries.pending`，超出 512 字节时截断并给出 `pendingMore`；没有有效引用时不出现该字段，已启用组件库摘要保持不超过 200 字节且逐字节不变。待用引用一直保留到用户清除，没有过期时间；引用的包被移除或停用时对 AI 隐藏，在工作台显示为“不可用”。复制到剪贴板的是 `lib:<id>/<name>`，`@lib:` 只是对话中的提法，工具不接受前导 `@`。
6. 项目页“存入外挂库”先把所选 FB/FC 及其闭包（被调块与接口 UDT）导出到数据根下的暂存目录，再复用 `ExtractComponentLibrary` 的校验与打包（完整引脚接口卡、依赖闭包、SHA-256），预览、审查后凭计划哈希写入。任何接口卡未从源码读到引脚时拒绝写入，不产生空卡。保存的包沿用工具行为，发布后即对 AI 启用。
7. 空库状态显示官方基准库的 SIOS Entry ID 文字说明（可复制编号，不联网获取），并提供显式操作“生成内置演示组件包”：只用仓库自有、MIT 许可的自编 SCL 样例（`templates/standards/tiamcp.basic`）生成一个 `tiamcp.demo-components` 包，在同一把锁内先写入“对 AI 停用”再发布，任何时刻都不会对 AI 可见为启用；不预装，默认会话输出与既有金样不变。安装只记入工作台活动日志，不新增审计事件种类。
8. 不携带、不下载任何西门子文件；本页不导入 `.al*`/`.zal*` 库文件，导入仍经 `ManageStandardPackage(import)` 的目录或 zip。

## 影响

- 控制管道线格式、管道名、审计格式、Openness 调用点与八版契约基线均不变。
- 目录与菜单测试中的页面数、`SizeOfSet` 与 Ctrl+8 断言按本决定有意改变，按 [ADR 0043](0043-recording-maintainer-approvals.md) 单独登记批准记录。
- 回滚到旧版更新器后，旧宿主把第 2 版状态文件当作格式错误，按失败关闭处理（不对 AI 启用任何组件库），可经启停恢复；清单为空时写第 1 版格式，减小影响面。
- 设计细节与分步见 `bin-build/refactor/tasks/BATCH-4.5-3-PLAN.md`（工作文件，不随发布分发）。
