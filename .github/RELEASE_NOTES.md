## Pi Harbor 2.1.0 更新

- **紧凑对话与折叠排版**：重构过程与工具折叠头为超紧凑模板，彻底消除双层嵌套空白占用；单步思考过程一键直达正文。
- **LaTeX 数学公式渲染**：自动解析输出中的块级 `$$...$$` / `\[...\]` 与行内 `$...$` / `\(...\)` 数学公式，同时保护代码块与普通金额。
- **Overview 默认以 `M` 为最小单位 + 历史使用率统计曲线**：Overview Tokens 统计默认以 `M` 展示（悬停查看精确整数），新增可按**小时 / 天 / 月 / 年**切换的交互式历史使用率统计曲线。
- **划选文字快捷引用 + 输入框独立引用占位块**：移除每条消息下方固定占位的引用栏；划选对话任意片段即可通过浮现快捷条或右键标记为引用，并在输入框顶部以独立 `“` 引用占位块呈现，发送时自动合并并清空。
- **完整继承 2.0.0 能力**：Obsidian Command 跨平台界面、右侧可折叠会话状态与资源栏（上轮耗时 + Tokens 占比）、输出文件卡片与右键「打开方式」、模型思考矢量动画。

## 下载说明

- **Pi-Harbor-Avalonia-win-x64.zip**：Pi Harbor 跨平台桌面版（Windows x64 便携版，推荐），解压后运行 `Pi-Harbor-Avalonia.exe`。
- **pi-harbor_2.1.0_amd64.deb** / **Pi-Harbor-linux-x64.tar.gz**：Pi Harbor 跨平台桌面版（Ubuntu / Linux x64 安装包与便携版）。
- **Pi-Harbor-Setup-win-x64.exe** / **Pi-Harbor-win-x64.zip**：Pi Harbor Windows 传统 WPF 安装版与便携版。
- **SHA256SUMS*.txt**：文件 SHA-256 校验清单。

所有包均自包含 .NET 10 运行库。请提前安装并配置 Pi；安装包未包含 Pi、Node.js 或模型凭据，不修改现有 Pi 会话。详见仓库 `CHANGELOG.md`。
