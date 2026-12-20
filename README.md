# QuotaTempo

**把 Codex 的剩余额度、重置倒计时和任务用量放在屏幕边缘。**

QuotaTempo 是一款 Windows 桌面小工具。写代码时，扫一眼浮窗就知道这周还剩多少额度。展开速览可以看今天用了多少 Token，打开用量页还能按项目、任务和模型查明细。

**QuotaTempo** is a Windows widget for Codex. Track quota resets, live token usage and cache hits, then explore your local history by project, task and model.

- **工作中**　小窗显示任务耗时、Token、输出速度和缓存命中率。双击任务可以回到对应的 Codex 对话。
- **任务结束**　可选的小票汇总本轮用量、耗时和参考价值。
- **不用时**　点击减号把小窗藏到屏幕边缘，点边缘把手就能恢复。

当前版本 **V1.37.1**。常驻小窗、托盘、跟随进程和部分统计使用 Rust。速览、详细面板、设置、小票和自动化仍使用 .NET 8 / WPF。查询官方额度时会短暂启动本机 Codex 的 App Server。

本项目在 [Codex Guardian](https://github.com/bluegunsmoke/codex-quota-guardian) 基础上独立维护，沿用 MIT 许可证并保留原作者版权声明。感谢上游贡献者。详见[来源与改动](docs/PROVENANCE.md)。

## 界面预览

以下截图来自 V1.37.1 的隔离演示环境，任务和用量均为模拟数据。演示环境没有登录真实账户，因此小窗显示离线，额度页保留上次读数。

![QuotaTempo 小窗与两个进行中的任务](assets/screenshots/widget.png)

![任务分析](assets/screenshots/task-analysis.png)

<details>
<summary>展开查看用量记录</summary>

![用量记录](assets/screenshots/usage-records.png)

</details>

## 当前功能

- 小浮窗、额度速览、详细分析三个层级；拖动吸附、支持置顶、手动刷新。
- 官方接口返回的额度窗口与重置时间；明确区分缺失、过期及刷新失败的数据。
- 本机用量按 UTC+8 的自然日统计，提供 7/30/90 天、1 年及全部记录视图；可选择日/周/月粒度和导出 CSV。
- 项目与任务分析：任务名称、总 Token、模型分布、输入/输出与缓存数据；已归档任务不出现在任务列表中。
- 任务总计旁展示人民币 API 参考价值；其他汇总可选择一种显示币种。参考价值不是实际订阅账单。
- 今日建议预算、使用节律预测及模型剩余 Token 情景估算。估算依赖历史覆盖、模型组成和公开费率，不是官方承诺。
- 跨窗口共享解析缓存与本机磁盘缓存；源记录改变后重新解析。
- 内嵌公共重置信息及来源链接；社区信号与已确认的官方重置时间分别展示。

## 运行环境

支持 Windows 10 2004 及以上版本的 x64 系统。请先安装并登录 Codex。主动读取额度使用 `%LOCALAPPDATA%\OpenAI\Codex\bin` 下的 `codex.exe`。如果官方接口暂时不可用，小窗会标明离线状态。

## 从源码运行

安装 .NET 8 SDK、Rust stable（x86_64-pc-windows-msvc）、Visual Studio C++ x64 工具和 Windows SDK。在 x64 开发者 PowerShell 里打开仓库根目录。

```powershell
dotnet publish .\src\CodexGuardian.App\CodexGuardian.App.csproj -c Release -r win-x64 --self-contained true -o .\artifacts\win-x64
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
.\native\Build.ps1 -Destination (Resolve-Path .\artifacts\win-x64).Path
.\artifacts\win-x64\CodexQuotaDesk.exe
```

运行时保留完整的 `win-x64` 目录。添加 `--dashboard` 可直接打开用量页，`--quick` 打开速览，`--settings` 打开设置。单独执行 `dotnet run` 会跳过 Rust 常驻入口。

## 开发验证

```powershell
cargo test --release --locked --manifest-path .\native\Cargo.toml
dotnet test .\tests\CodexGuardian.Tests -c Release
```

比较内存时，请分别记录小窗、官方额度刷新、打开详情和收起后的工作集。官方子进程和详情面板的峰值会明显高于小窗常驻值。

## 数据与隐私

软件会读取本机 Codex 状态、任务名称与使用日志。日志文件可能包含对话正文；解析过程提取用量、模型、时间、任务标识与工作目录，不把正文保存到本软件缓存。部分任务标题和工作目录本身也可能是私人信息。

账户隔离使用 App Server 返回的账户资料；本机 `account-profiles.json` 会保存账户类型/邮箱与本地标识的映射。默认数据位置为 `%USERPROFILE%\.codex-guardian\data`，也支持 `CODEX_GUARDIAN_HOME`。

不要把自己的 `.codex`、`.codex-guardian`、用量缓存或真实会话日志提交到仓库。网络访问范围、保存字段与限制见 [隐私说明](docs/privacy.md) 和 [安全说明](SECURITY.md)。

## 已知限制

- 目前未完成多台电脑、不同安装路径和多屏 DPI 的完整验证。
- 本机日志不一定覆盖其他设备或云端使用；官方账户汇总的 UTC 日期与本机 UTC+8 自然日不是同一口径。
- 剩余 Token、耗尽时间和公共重置信号都是有条件的参考信息；样本不足、Fast、长上下文或未知模型可能影响结果。
- 当前界面使用简体中文，任务名称等用户数据保留原文。
- `docs/release-audit-*`、部分脚本及早期变更记录继承自上游，不能当作本版本已经通过相同发布审计的证据。首次公开发布前需要重新核对这些流程。

## 贡献与许可

欢迎反馈可复现问题、提交小范围修复和兼容性改进。请先阅读 [贡献指南](CONTRIBUTING.md)。

本项目沿用 [MIT License](LICENSE)。源代码和分发包应保留原版权与许可文本，以及 [第三方声明](THIRD-PARTY-NOTICES.md)。上游贡献不属于本分支维护者的原创贡献。

CodexQuotaDesk 与 OpenAI 无隶属、赞助或背书关系。OpenAI、Codex 及其他商标属于各自权利人。
