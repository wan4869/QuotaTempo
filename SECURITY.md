# 安全说明（当前分支）

安全问题请勿在公开 Issue 中附带账户资料或原始会话。公开仓库尚未建立，本分支的私密漏洞报告渠道尚未配置；首次公开前应启用 GitHub private vulnerability reporting 或明确私密联系方式。

当前分支会读取 Token 日志、任务状态及 App Server 的多个只读方法，并将部分派生数据缓存到本机。账户映射可能含邮箱，缓存可能含任务标识与路径；准确字段见 [隐私说明](docs/privacy.md)。不能将“只请求一个额度方法”“日志中只有额度数字”当作当前完整行为说明。

下面保留的是上游及早期版本的安全要求/发布工具说明，不是当前 V1.0.1 已完成全部审计的证明。保留在仓库中的安装、发布工具仍必须遵守其已有校验和限制；本次文档整理没有删除或禁用相关实现。手工制作的朋友试用包尚不能宣称已经走完这些发布流程。

---

## 上游及早期说明（保留原文）

# Security policy

Until the first stable release, security fixes are applied to the default branch.

Do not open a public issue for a vulnerability that could expose local Codex data or credentials. Use GitHub private vulnerability reporting when it is enabled for the repository.

Never attach `auth.json`, session JSONL files, prompts, source code, cookies, or access tokens.

## Security boundaries

- Guardian must not read `%USERPROFILE%\.codex\auth.json`.
- Providers must not transmit local session data.
- Active quota refresh may invoke only the fixed read-only `account/rateLimits/read` method through a currently running Codex executable normalized beneath `%LOCALAPPDATA%\OpenAI\Codex\bin`; arbitrary paths and methods are rejected.
- Active refresh has an eight-second timeout, does not persist raw protocol output or stderr, and never reads or supplies credentials.
- Logs and history may contain quota numbers and timestamps only.
- Invalid or unknown provider data must fail closed.
- Release installation requires a matching SHA-256 checksum before extraction.
- The installer rejects ZIP path traversal, symbolic links, more than 2,000 files, and expanded content above 350 MB.
- Runtime history and notification logs have independent hard byte ceilings.
- Follow-Codex startup is opt-in, user-scoped, and restricted to packaged `OpenAI.Codex_*` executable paths; the watcher itself has no network client, logging, elevation, or arbitrary command input.

## Release integrity

GitHub Actions use read-only repository permissions and third-party actions pinned to full commit SHAs. Automated dependency updates monitor both NuGet and GitHub Actions. Release ZIPs must be published with the generated `.sha256` asset.

The first release candidate is not code-signed. A SHA-256 checksum protects against accidental corruption and mismatched assets, but it does not replace publisher identity verification if the release account itself is compromised. Code signing or a verifiable provenance workflow remains a post-candidate hardening item.
