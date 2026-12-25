# CodexQuotaDesk 更新记录

## V1.38.6 · 2026-12-25

- 修复移动到新项目的对话仍留在旧目录的问题。项目和对话详情分开显示本周期的周额度占比、累计消耗和记录匹配率。
- 移除「今日建议剩余 Token」。速览保留本机今日用量，打开「预测」时才计算额度趋势和各模型估算。
- 速览先显示同一周期的本机记录并标明时间，后台更新额度。逐轮明细也改在后台整理。

## V1.38.5 · 2026-12-25

- 「对话」里的项目跟随 Codex 当前的列表和排序。新建的空项目也会显示，归档或移除的项目不再从旧配置里冒出来。
- 打开「对话」时会定期检查项目变化。项目库暂时读不到时，先显示本机保存的列表，标注「待同步」。
- 重新展开时可以先看到当天上次记录的 Token 数和时间。遇到文件占用会自动重试，跨天或清除用量记录后不再显示旧数字。

## V1.38.4 · 2026-12-24

- 悬浮窗放久了再展开，鼠标移到右上角时会提前准备速览控件。移开不点，约 3 秒后释放。松开鼠标确认展开后才启动监测。
- 速览展开后，趁界面空闲先排好「额度与用量」页面。今日 Token 和本机用量图读完就显示，官方额度另行刷新。
- 关着面板时新产生的日志可以并行读取。速览首次读完的会话，切到完整历史时可以直接复用，减少重复扫描。

## V1.38.3 · 2026-12-24

- 鼠标在展开按钮上稍作停留时，后台会提前准备速览。没点开的话，约 3 秒后自动退出。启动面板期间，悬浮窗仍能处理鼠标操作。
- 再次打开面板时，较大的会话日志从上次保存的位置继续读。不同文件可以同时读取。
- 打开「预测」时，周额度曲线和各模型可用量分别计算，哪一项先算完就先显示。两项都不用再等对话标题和项目统计加载完。

## V1.38.2 · 2026-12-22

- 按下展开按钮时就开始准备速览，松手后打开。移出按钮再松手可以取消。
- 打开「额度与用量」时，窗口和本机用量同时加载。已有的本周额度和今日 Token 先显示，用量图无需等预算预测完成。
- 复用当天已经更新的汇率，避免每次展开都重新请求。
- 预算基准有冲突时，速览和详情会提示需要核对，不再一直显示「正在同步」。

## V1.38.1 · 2026-12-20

- 收起速览后，悬浮窗的字重保持一致。立刻再点展开，也能在原来的按钮位置打开速览。
- 首次展开先显示悬浮窗上的任务。今日用量读完前显示「读取中」，避免短暂显示为零。

## V1.38.0 · 2026-12-20

- 新模型沿用现有计价方式时，程序可从 OpenAI 官网更新单价，重新估算本机记录。断网保留缓存。
- 小票可以单独隐藏金额。关掉小票后，时长和音效等选项一起收起。
- 缺价或缺少用量明细时，合计金额标为「部分计价」。有独立单价的模型快照优先使用自己的价格。
- 更新 GPT-5.6 Sol 内置价格，涵盖标准和 Fast 模式的短、长上下文。
- 将测试和旧发布说明中的具体路径改为示例路径。

## V1.37.1 · 2026-12-20

- 显示名称统一为 QuotaTempo。
- 托盘图标随常驻进程保留，展开、收起和切换设置时复用同一图标。速览以点击时的展开按钮为锚点。
- 已核实的单账号额度在原刷新周期内复用，减少速览启动时的重复查询。手动刷新仍会重新读取。

## V1.37.0 · 2026-12-20

- Rust 常驻小窗与托盘支持拖动吸附、边缘恢复、任务滚动、倒计时和手动刷新。
- 按需加载速览、详情、设置与小票，关闭后释放托管界面进程。
- 额度查询改用限时连接。记录本机常驻工作集时需单列 Codex 子进程峰值。
- 小窗与面板共享最近确认的额度，保留自动暂停阈值的触发状态。

## V1.12.2 — 2026-10-11（性能优化）

- 有界分块读取大型日志正文，保留后置元数据和半写语义；缓存命中不再重复聚合，缓存覆盖范围不被较窄查询缩小，改为流式落盘。
- 预测直接处理历史行并复用每日分组，避免重建报表；详情加载等待分析完成，累计API价值复用同一报告。
- 工作中数据按秒合并刷新，移除重复托盘刷新；保留首次工作检测。
- 移除退役WindowsAppSDK通知依赖与无用语言资源，保持自包含启动；改进原位发布清理及进程退出等待。
- 38项定向测试、32项控件场景通过；性能和磁盘证据见outputs/performance-v1.12.2。

## V1.12.1 — 2026-10-09（本地修复）

- 修复同账号／同重置周期内超过30分钟的额度观测被整段丢弃的问题；保留跨账号和重置边界的归属限制。
- 修复调用结束但Token记录不变时速度历史不更新；速度按时长状态独立刷新，工作数量变化可触发详情更新。
- 纳入已有输出的未结束调用，显示阶段均速；补齐同会话的root-turn匹配，按最后输出记录的UTC+8日期归类跨日调用。
- 两个图表以虚线连接缺少记录的日期间隔，不生成缺失日期的额度或速度数值；实线仍表示实际已记录的数据。

## V1.12.0 — 2026-10-09（本地更新）

- 任务／项目详情的每日调用趋势增加 Token／额度切换。额度模式按 UTC+8 显示逐日已匹配区间消耗、覆盖率和模型归属；缺失额度观测留空，不能视为零消耗。
- 每日输出速度改用与额度可用时间区间相同的图表组件：均速实线、最低／最高范围、十字线、当前位置浮动提示和拖动／滑块查看。7／30 天和当日调用明细保留，缺失时长的日期不连线、不插值。
- 现有额度预测的百分比坐标和插值逻辑保留。

## V1.11.0 — 2026-10-08（本地更新）

- 项目、任务与逐轮详情增加已观测周额度的归属估算和 Token 覆盖率；不跨账号、重置或长观测缺口分配，不把缺失读数显示为零。
- 保留指定模型与完整响应对象中的返回模型；有可靠返回标识且归一化后不一致时打印异常小票，别名与自动选择不误报。当前 Codex 本地日志未普遍记录返回模型。
- 新增每日平均输出速度图和逐轮速度，按 UTC+8 汇总；日图展示首末、最低最高及时间加权平均，7/30 天切换和长列表分页。
- 各图使用一致且区分明确的模型颜色；概览／用量明细使用小型梯形包裹与标签翻页过渡，不对整页做动画。
- 移除近期安排界面，预测继续依据历史活跃记录；简化概览描述，细节保留在悬停提示中。优化详情文字换行与边界。

## 开源准备（未发布）

- 明确 Codex Guardian 来源、MIT 许可及本分支维护范围。
- 更新隐私、贡献、构建与首次开源说明，补齐分发包许可证。
- 本地准备不代表已创建 GitHub 仓库或通过公开发布审计。

## V1.0.24 — 2026-09-27（本地版本）

- 最小浮窗接入 Windows 桌面背景模糊，玻璃高光限制在圆角边缘，移除盖过内容的宽斜条；内部分区使用更轻的填充与描边。
- 状态区改为有明确工作文字的深色胶囊，周额度与 5 小时额度采用对齐的双列指标，计时使用独立的小标签。
- 空闲时收起空任务面板；拖动或隐藏时停止内部循环动画。定向检查覆盖浅色、深色、空闲、工作、文字对齐与展开收起。

## V1.0.23 — 2026-09-27（本地版本）

- 一级浮窗状态点在工作时展开为任务数胶囊；浮窗采用高透光分层渐变，工作扫光增加同步的玻璃高光层。减少动画时保留静态效果。
- 工作时长使用更清楚的“用时”标签；拖动松手仅按就近与原边缘吸附，不再按速度甩向另一侧。
- 额度与用量详情增加每日已观测周额度下降下限、所选日期的模型 API 等价值与高消耗模型参考；缺失观测或价格时明确显示限制。
- 汇率在启动时及每天自动检查，设置页仅显示汇率日期与更新状态；补录 GPT-6 Sol/Luna 的公开标准 API 价格。

## V1.0.22 — 2026-09-27（本地版本）

- 一级浮窗状态呼吸点增加与卡片一致的圆形底座和细边界；沙漏与缓存文字垂直居中，并拉开与进度条的距离。
- 甩动须同时满足实际拖动距离、有效采样时长和更高释放速度；轻拖优先回到原边缘，普通贴边动画更迅速。
- 点击打断贴边动画时，松手后继续贴回原边缘，避免浮窗停在屏幕中途。

## V1.0.21 — 2026-09-27（本地版本）

- 一级浮窗左上角的 Codex 字样改为状态点：空闲时静止，工作时呼吸；“减少动画”开启时保持静态。
- 每条工作任务的缓存信息右侧显示翻转沙漏和从该轮任务开始计时的时长，按一级浮窗现有刷新节奏更新。

## V1.0.20 — 2026-09-27（本地版本）

- 会话文件变更后直接触发用量读取；连续事件合并，绕过原先 3 秒的定时读取间隔，完成后立即更新一级浮窗。定时读取仍覆盖文件事件遗漏。
- 任务标题查询移到后台，工作状态在尚无真实 Token 记录时明确显示等待 Codex 写入。
- 会话结束提示沿用一级浮窗的外壳和内卡片层次，保持原有自动淡出及向屏幕边缘滑动关闭。

## V1.0.19 — 2026-09-25（本地版本）

- 当前额度改为和今日 Token 预算一致的整宽卡片；额度窗口逐行展示，不再因数量为奇数而留出空列。
- 用量记录把日期范围做成一组分段切换控件，前后时段箭头紧邻范围选项，保留 7 天、30 天、90 天、1 年与全部功能。

## V1.0.18 — 2026-09-25（本地版本）

- 额度与今日预算改成同宽的纵向分区，消除原先双列高度不一致造成的大块空白。
- 额度项维持两列紧凑排列，预算项横向展示剩余、建议和已用 Token，和其他分区保持一致。

## V1.0.17 — 2026-09-25（本地版本）

- 当前额度改为两列紧凑排列，累计 API 参考价值移至用量记录下方，缩短顶部占用空间。
- 用量记录把当前选中的日期和 Token 放到图表上方，强化选中柱的底色与边框；范围合计降为辅助文字。
- 移除“重置信号 · Tibo Radar”页面和后台轮询，不再用公开承诺调整今日预算。

## V1.0.16 — 2026-09-25（本地版本）

- 三级额度与用量页面沿用一级、二级窗口的浅色外壳与低对比度圆角分区；把额度、今日预算和累计 API 参考价值放在首屏，今日及近 7 日数据紧随其后。
- 用量记录与预测区域使用同一分区风格，移除不需要的 CSV 导出入口和代码；会话查看内容保持不变。

## V1.0.15 — 2026-09-25（本地版本）

- 恢复额度与用量原有配色；将额度条合并成一组纵向信息，并把用量记录紧接额度显示，再呈现本机统计与预算。
- 用量记录改为先选范围和分组、再看总量与图表，模型图例放到图表下方。
- 按模型名称固定图表颜色，切换日期范围或粒度后同一模型保持同色。

## V1.0.14 — 2026-09-25（本地版本）

- 将额度与用量概览改为更接近 Codex 的浅色布局：统一配额卡片、四项摘要、今日预算、预测与重置信号的层级和色彩。
- 用量记录与额度图表改用低饱和中性色和绿色强调；会话与任务查看内容保持原样。

## V1.0.13 — 2026-09-24（本地版本）

- 用拖动期间的实际鼠标位移判断松手速度，停顿后不再误判为甩动；提高快甩阈值，轻拖恢复更明确的就近贴边。
- 松手动画每帧只移动窗口一次，位图缓存保持到吸附完成，再恢复工作边框和完成提示。
- 使用隔离 WPF 窗口测量静止、真实拖动和固定吸附的窗口位移间隔，记录在本地验证报告。

## V1.0.12 — 2026-09-23（本地版本）

- 快速甩动按方向获得惯性滑行，再平滑停靠对应边缘；慢速释放仍停靠最近边缘。
- 飞行动画期间继续暂停工作边框动效与完成提示，避免定时刷新造成跳动；停靠结束后恢复。

## V1.0.11 — 2026-09-23（本地版本）

- 拖动一级浮窗期间暂停工作边框动效，并暂时隐藏完成提示，减少逐帧更新。
- 松手时缩小速度外推距离，吸附动画更缓和，最终仍固定在最近的屏幕边缘。

## V1.0.10 — 2026-09-23（本地版本）

- 一级浮窗采用外层圆角容器包住额度、任务两张内层卡片；两张内层卡片仍独立分区。
- 工作动效恢复为围绕整张外层浮窗运动，待命时仅保留静态外框。

## V1.0.9 — 2026-09-23（本地版本）

- 去掉包住两张卡的整体工作动效边框，额度卡和任务卡作为独立圆角浮块显示。
- 工作动效只沿任务卡边缘运行，待命时恢复任务卡原有边框。

## V1.0.8 — 2026-09-23（本地版本）

- 一级浮窗额度卡与任务卡圆角加大，宽度从 340 缩至 324，空闲高度从 184 缩至 170。
- 收紧内边距并调整更新时间位置，避免压住卡片底边；工作中任务卡仍随任务数增高。

## V1.0.7 — 2026-09-23（本地版本）

- 一级浮窗拆分为独立的额度卡和任务卡；任务开始后任务卡增高展示明细。
- 展开按钮模板增加整块可命中的淡色背景；二级操作按钮采用同样的点击区域。
- 中英文切换后重新绘制任务名称与 Token，修复重新打开时偶发文字未显示。

## V1.0.6 — 2026-09-23（本地版本）

- 一级和二级切换时先完成一级窗口尺寸更新，再按最终按钮位置对齐。
- 窗口切换动画结束后同步 WPF 鼠标命中状态，照顾鼠标停在原处的操作。

## V1.0.5 — 2026-09-23（本地版本）

- 最小浮窗工作时按任务数量展开，直接显示任务名称、本轮 Token 及缓存命中／未命中比例进度条。
- 额外 credits 余额仅在二级额度卡显示；结束用量提示 8 秒后自动淡出，悬停时暂停。
- 周额度、5 小时额度与工作中 Token 采用逐步滚动的翻牌数值效果，同时保留原额度变化提示。
- 一级展开按钮改为单向展开；连续点击不会反向收起，二级收起按钮保持独立。

## V1.0.4 — 2026-09-22（本地版本）

- 工作中的 Token 可点击查看各对话名称与本轮用量，实时更新。
- 移除最小浮窗底部重复的周／5 小时额度，接入官方额外 credits 余额；二级额度卡同步显示。
- 结束提示缩为 280×72 的名称与 Token 两行卡片。
- 额度下降明确标注额度窗口和下降数值，增加数字高亮及 6 秒提示。
- 快速连续展开／收起执行最后一次点击，修复动画期间丢弃操作的问题。

## V1.0.3 — 2026-09-22（本地版本）

- 最小浮窗显示正在执行的本轮 Token 合计，每 3 秒读取本地记录，并显示账号周／5 小时剩余额度。
- 对话结束显示用量提示卡，支持向吸附边缘移动鼠标关闭、逐条关闭和边缘避让。
- 按轮次区分 Token，计入本轮子任务；保留延迟到达记录，并标识停止状态与过期额度。

## V1.0.2 — 2026-09-14（本地版本）

- 补齐轻量启动观察器，并修正主程序改名后的跟随启动目标。
- 中英文即时预览，取消恢复原语言、保存后记忆，并同步已打开窗口。
- 补齐浮窗、设置、用量记录与预测的英文文案。

## V1.0.1 — 2026-09-14（本地版本）

- 任务列表移除金额；打开任务后在总计旁显示人民币参考金额。
- 清理重复金额，修复取消选择后的旧金额残留。
- 重排用量记录的范围、汇总、工具栏与日期明细。

## V1.0.0（本分支早期迭代汇总）

- 多层桌面交互、中文用量与项目/任务分析、日预算与额度情景预测。
- 默认保持打开、边缘吸附、卡片排版与图内时间查看。
- 内存/磁盘用量缓存、API 参考价值和相应定向检查。

这些内容包含对上游能力的修改和扩展，不表示全部从零原创。下文保留原有上游及早期变更记录，不能用作本分支公开发布或完整测试的证明。

---

# Changelog

All notable changes will be documented in this file. The format follows Keep a Changelog, and releases use semantic versioning.

## [Unreleased]

### Added

- Local Codex session quota provider.
- Five-hour and weekly quota widget.
- Fresh, stale, expired, and unavailable states.
- Local sanitized history, predictor, advisor, diagnostic CLI, and system tray.
- Seven-calendar-day token chart, recommended daily maximum, weekly token estimate, and quota exhaustion estimate.
- Explicit data retention, safe export, and two-step history clearing.
- Context-aware four-level notification delivery with actionable Active notices.
- Native Windows app notifications with view-quota-details and silence-until-reset actions, plus a desktop fallback.
- Complete Simplified Chinese and English interface switching with persisted language preference.
- Minimal dark, glass, cyber, ember, aurora, and moss themes plus Per-Monitor V2 DPI support.
- Codex Skill workflows for environment detection, install, diagnose, repair, upgrade, and confirmation-first uninstall guidance.
- Optional `CODEX_GUARDIAN_HOME` for placing both the application and local data on another drive.
- Window-duration-based quota parsing with independent five-hour/weekly freshness and last-trusted local fallback.
- Always-visible dual quota tracks in the collapsed desktop capsule.
- Bottom-right docking with move-lock enabled by default and an explicit unlock control.
- A theme-independent low-presence display mode that can be combined with every palette.
- In-capsule refresh feedback that distinguishes a newer event, no change, and scan failure.
- A tray-only desktop-widget shell with state-aware show/hide commands and no taskbar button.
- Distinct local-activity flow and confirmed quota-change feedback, including percentage-point deltas; activity remains ambient without a persistent text badge.
- Transactional appearance preview in Settings: palette and ambient changes update both an inline capsule preview and the desktop widget, while Cancel restores the previous appearance.
- Sakura, frost, tidal, and solar palettes plus optional bounded petals, snow, fireflies, and starfall ambient effects.
- Optional follow-Codex startup using a trimmed local watcher with packaged-process allowlisting, one-launch-per-Codex-lifetime behavior, and immediate quota refresh.
- Startup and manual active quota refresh through the signed, running Codex app-server, with strict timeout/retry limits and local JSONL fallback.

### Changed

- preview.17 adds prominent used/remaining daily-budget figures, replaces model filters with an always-visible model breakdown, and groups active tasks by project or working directory with project summaries and task drill-downs.
- preview.16 preserves full date labels with horizontal navigation, verifies Tibo full posts through a public mirror, converts Bay Area commitments to UTC+8, and applies only future automatic-reset commitments to the budget deadline while keeping account-cycle accounting intact.
- preview.15 restores legacy token-count dates without double-counting modern turns, embeds public reset signals, releases budget reserves near the fixed reset deadline, softens task boundaries, and improves nested pixel scrolling and refresh position retention.
- preview.14 adds second-by-second reset countdowns, 7/30-day model-filtered usage records, segmented navigation, immediate number-format updates, and an observation-calibrated daily budget with reset-bounded exhaustion estimates.
- Usage details now include every top-level Codex task, merge child-agent usage into its parent, use compact arrow-free scrollbars, and support four-digit or three-digit number grouping.
- The usage-details view now has task-name search, clearer selection and empty states, compact task rows, summary badges, metric tiles, and model-usage cards.
- The dashboard replaces quota trend projections with daily Token history and weekly usage guidance.
- The capsule now prioritizes remaining percentages and reset timing over low-frequency chrome actions.
- Partial quota metadata keeps available windows live while missing windows are labeled instead of failing the whole snapshot.
- Ambient state now coordinates border, status glyph, number color, and breathing; Passive advice expands an in-capsule forecast briefly without a system toast.
- Settings now use the capsule's surface, hairline, spacing, button, and control language.
- Position locking now freezes the user's current location; bottom-right docking is only the first-run default.
- User-hidden windows stay hidden during Passive advice; reduced-motion mode keeps transient signals static.
- Ambient effects use local vector particles only and stop when the window is hidden, system animations are disabled, reduced-motion mode is active, or WPF falls back to rendering tier 0.
- Windows sign-in startup and follow-Codex startup are mutually exclusive; follow mode is off by default and fully removes its current-user startup entry when disabled.
- The widget no longer waits for a new task event before attempting a current quota snapshot; successful startup probing runs once, while ordinary interval refreshes remain local.

### Security

- Provider is read-only, rejects unknown window shapes, and degrades safely window by window when metadata is partial.
- Guardian never reads Codex credentials or accepts an arbitrary executable path. Active refresh invokes only `account/rateLimits/read` through a running Codex executable under its user-local installation path; malformed responses fail closed.
