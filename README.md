# WPS Zotero Citation Navigator

**WPS 引文跳转助手**让你在 Windows 版 WPS 文字中，按住 Ctrl 单击 Zotero 的数字引文，在正文与文末参考文献之间跳转。

- 从正文点引文编号，跳到对应的参考文献。
- 在文末点刚跳到的编号，回到出发位置。点其他编号，跳到该文献在正文的首次引用。
- Zotero 刷新编号后按当前编号定位，无需为论文建立书签。

## 安装

下载 [1.3.1 Windows 离线安装包](downloads/wps-zotero-citation-navigator-1.3.1-windows.zip)，解压后按 [安装教程](docs/安装教程.txt) 操作。安装程序会为当前 Windows 用户安装 WPS 加载项和 Ctrl＋单击助手。助手在用户登录时启动。

需要支持「WPS 加载项」的 Windows 桌面版 WPS 文字。导航功能在 WPS 12.1.0.29670 上验证过。要在 WPS 中添加、编辑或刷新引文，请使用目标电脑上的 Zotero 工具栏。

## 验证

用包含 Zotero 数字引文的文档副本测试。先 Ctrl＋单击正文的 `[1]`，再 Ctrl＋单击文末的 `[2]`，应到正文中对应的 `[2]`。也可以从文末的 `[1]` 返回刚才的位置。

## 源码与构建

- [src/addin](src/addin) 包含 WPS 功能区和引文定位代码。
- [src/windows](src/windows) 包含 Windows 手势助手与离线安装程序。
- 在 Windows PowerShell 中运行 `./scripts/Build-Installer.ps1` 可从源码构建离线 ZIP，输出到 `build/`。构建使用 Windows 上的 .NET Framework 编译器。

安装程序和手势助手为未签名的本地程序。受机构设备管理的电脑请由管理员审核安装包。
