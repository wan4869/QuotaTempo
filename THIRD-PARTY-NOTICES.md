# Third-party notices

CodexQuotaDesk is derived from [Codex Guardian](https://github.com/bluegunsmoke/codex-quota-guardian) under the MIT License. The original copyright and full permission notice are preserved in `LICENSE`. Its Windows build also uses the following third-party components:

- [.NET 8 and WPF](https://github.com/dotnet/runtime), distributed under the MIT License with their respective third-party notices.
- [Windows App SDK Foundation and Runtime](https://github.com/microsoft/WindowsAppSDK), distributed under Microsoft's Windows App SDK license. Codex Quota Desk uses the App Notifications projection and does not use the WinUI, Widgets, AI, ML, or WebView2 component packages.
- [Microsoft Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons), distributed under the MIT License. The refresh, lock, unlock, expand, and collapse vector paths are embedded from its regular 20px icons.
- [xUnit.net](https://github.com/xunit/xunit) and [Coverlet](https://github.com/coverlet-coverage/coverlet), development-only test dependencies distributed under the Apache-2.0 and MIT licenses respectively.

The authoritative license and notice files for each dependency remain available from its linked upstream project and NuGet package. These components are not endorsed by or affiliated with Codex Quota Desk.


Fluent toolbar SVG assets (refresh, settings, lock, unlock, collapse):
https://github.com/microsoft/fluentui-system-icons

Copyright (c) Microsoft Corporation. All rights reserved.

MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.


## Bundled license texts

## Product identification artwork

The current receipt uses the QuotaTempo name. The old reference image copied from the local Codex installation is excluded from the public source set. The Codex and OpenAI marks remain the property of their respective owners.

The `licenses/` directory carries license and notice texts copied from the installed .NET runtime and Windows App SDK NuGet packages used by this build. Distribute this directory together with `LICENSE` and this notice. Other dependency terms remain governed by their original license files; this notice does not relicense third-party code.

ZstdSharp.Port 0.8.8 (MIT), Copyright (c) 2021 Oleg Stepanischev. Used for streaming decompression of Codex JSONL history. See licenses/zstdsharp.port/LICENSE and https://github.com/oleg-st/ZstdSharp .

## Rust components

The desktop host, index, usage engine and follow watcher use the crates pinned in native/Cargo.lock. Their notices are included in licenses/rust-dependencies.txt.
