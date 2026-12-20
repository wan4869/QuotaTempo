# QuotaTempo

我用 Codex 时最常看的两个数字，是这周还剩多少额度，以及手头这个任务已经跑了多久。以前得来回切窗口，现在把它们放在了屏幕边上。

![两个任务同时运行时的小窗](assets/screenshots/widget.png)

**Windows 10 2004 及以上 · x64 · 简体中文**　[从源码运行](#从源码运行) · [数据与隐私](docs/privacy.md) · [更新记录](CHANGELOG.md)

QuotaTempo is a Windows widget for Codex. It shows quota resets, live token usage and task receipts. The interface is in Simplified Chinese.

## 平时怎么用

- **看剩余额度**　先登录 Codex，再运行 `CodexQuotaDesk.exe`。小窗显示周额度和重置倒计时。部分套餐还会显示 5 小时额度。离线时会标出来，旧读数可能已经过期。
- **看正在跑的任务**　每行显示任务名、耗时、Token 数、输出速度和缓存命中率。双击一行回到对应的 Codex 对话。速度根据已经写入的记录计算，日志没更新时数字也不会跟着变。
- **找出哪个任务用得多**　点小窗右边的箭头展开速览，再点「额度与用量」。在「对话」里选项目或任务，可以按模型看明细。「用量」里的本机记录支持按天、周、月查看，也可以导出 CSV。
- **收起来**　拖动小窗可以吸附到屏幕边缘。点减号会留下一个把手，点它就能恢复。托盘菜单也能打开设置。

![对话页按模型拆分用量](assets/screenshots/task-analysis.png)

<details>
<summary>查看用量页截图</summary>

![按日期和模型查看 Token 用量](assets/screenshots/usage-records.png)

截图使用模拟记录。演示环境没有登录真实账号，因此截图里的额度停留在上一次读数。

</details>

## 每次出新模型，都要更新软件吗？

从 **1.38.0** 起，如果新模型已经列在 [OpenAI 的公开价目表](https://developers.openai.com/api/docs/pricing)里，而且沿用现有计价方式，通常不用等新版本。

打开速览、详情或小票时，程序会读取本机缓存，按天检查官网价格。碰到还没有价格的当前模型，也会尝试更新。两次联网检查至少间隔一小时。请求只下载同一份公开表格，模型名、任务内容和用量都留在本机。

拿到价格后，已有记录也能重新估算。官网还没公布单价，或日志里只有总数时，Token 仍会计入统计。如果只有一部分能算出金额，界面会写明「部分计价」。断网时沿用上次保存的价格，首次使用时还有内置价格表。官网改表格格式或推出新的计费方式时，仍可能需要更新程序。

## 小票能关吗？

在「设置 → 任务小票」里关闭「任务结束时显示小票」即可。只想看用量和耗时，可以单独关闭「在小票上显示 API 参考金额」。显示时长可以选 3 秒、8 秒、15 秒或手动关闭。改完记得点「保存更改」。

## 为什么金额和额度对不上？

| 界面上的数字 | 它代表什么 |
| --- | --- |
| 周额度、5 小时额度 | 来自 Codex 返回的额度窗口。任务分摊依据前后读数估算，同时跑多个任务时会有误差。 |
| 本机 Token | 这台电脑上的日志记录，按北京时间分天。跨设备使用、归档、日志缺失和官方汇总按 UTC 分天，都可能造成差异。 |
| API 参考金额 | 按公开 API 单价和汇率折算的估计值。订阅不会因此额外扣款。实际支出请看官方账单。 |
| 还能用多久 | 根据历史使用节奏、模型和额度变化估算。换模型、开加速或突然跑大任务都会影响结果。 |

金额会区分普通输入、缓存读取和输出。缓存写入按 30 分钟档估算，推理 Token 已包含在输出里。支持长上下文分档的模型，单次输入超过 272,000 Token 时按长档计算整次请求。未记录速度模式时按标准价估算。工具费、税费、特殊折扣等不在估算内。旧记录按可用的参考价重新计算，无法复原每笔交易当时的账单。

## 从源码运行

仓库里放的是源码。请先安装 .NET 8 SDK、Rust stable（x86_64-pc-windows-msvc）、Visual Studio 的 C++ x64 生成工具和 Windows SDK。在 x64 开发者 PowerShell 中进入仓库根目录，依次执行下面的命令。

```powershell
dotnet publish .\src\CodexGuardian.App\CodexGuardian.App.csproj -c Release -r win-x64 --self-contained true -o .\artifacts\win-x64
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
.\native\Build.ps1 -Destination (Resolve-Path .\artifacts\win-x64).Path
.\artifacts\win-x64\CodexQuotaDesk.exe
```

保留完整的 `win-x64` 目录。启动时可加 `--quick`、`--dashboard` 或 `--settings`，分别打开速览、用量页或设置。直接执行 `dotnet run` 会跳过 Rust 常驻入口。

小窗和托盘由 Rust 运行，速览、详情、设置和小票按需加载 .NET 8 / WPF。查额度会短暂启动本机的 Codex App Server，打开详情也会比只留小窗占用更多内存。当前会从 `%LOCALAPPDATA%\OpenAI\Codex\bin` 查找 Codex，其他安装方式和多屏缩放还需要更多实测。

开发者可以运行以下测试。

```powershell
cargo test --release --locked --manifest-path .\native\Cargo.toml
dotnet test .\tests\CodexGuardian.Tests -c Release
```

## 数据放在哪儿？

默认放在 `%USERPROFILE%\.codex-guardian\data`，也可以用 `CODEX_GUARDIAN_HOME` 指定根目录。程序读取本机 Codex 会话日志，日志可能包含对话正文。账号映射里可能有邮箱，任务标题、路径、截图和 CSV 也可能暴露项目信息。反馈问题时请先打码，别把整份日志、缓存或登录文件贴到 Issue 里。

价格、汇率、公共重置信号和官方额度需要联网。具体请求和本机保存的字段见[隐私说明](docs/privacy.md)与[安全说明](SECURITY.md)。

## 来源与许可

QuotaTempo 基于 [Codex Guardian](https://github.com/bluegunsmoke/codex-quota-guardian) 独立维护，沿用 [MIT 许可](LICENSE)，保留原作者声明。感谢上游贡献者。项目与 OpenAI 无隶属关系。

[来源与改动](docs/PROVENANCE.md) · [第三方声明](THIRD-PARTY-NOTICES.md) · [贡献指南](CONTRIBUTING.md)

仓库内部分旧发布报告和脚本继承自上游，描述的是当时的版本。
