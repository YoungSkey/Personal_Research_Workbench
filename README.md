# 个人科研工作台

当前维护版本为 **v1.0.2**。v1.0 已通过用户验收。

个人科研工作台是一款运行在 Windows 11 x64 上的本地科研资料管理与阅读应用。它提供文献库、课题分类、PDF 阅读、批注、笔记、内嵌浏览、导入预览、任务中心、回收站、备份恢复、本地搜索和 PPT 演示。

## v1.0.2 课题树

- 「我的课题」按实际父子关系排列，已有子课题自动归位。名称和中栏标题按宽度换行，悬停可查看完整路径和简介。
- 单击名称查看文献，单击箭头或双击有子课题的行可以展开、折叠。左右方向键可以在上下级间导航。课题树记住折叠状态，新建或移动后会展开上级并选中目标。
- 标题旁的加号新建顶层课题。把鼠标移到某行点击「…」，或右键、按 Shift+F10，可以新建子课题、修改、移动或删除该课题。
- 把课题拖到新上级，停留片刻可展开目标，拖到「我的课题」可移回顶层。松开后需确认。Esc 取消。移动会保留子树及原有文献关联。
- 父课题汇总所有下级的在库文献，同一篇只显示、计数一次。拖动直接归属于当前课题的文献可移动归属，按住 Ctrl 可追加归属。选区含仅来自下级的文献时，整组选中文献只追加到目标，保留原归属。
- 拖动左栏分隔条可调整宽度并自动记忆。默认 280 DIP，空间允许时可调至 220–420 DIP，双击分隔条恢复默认宽度。

## v1.0.1 更新

- 修复文献库为空时「我的课题」停留在旧列表的问题。新建后自动选中，修改名称、颜色或父级后立即刷新，删除后同步子课题位置。已有课题无需重新创建。
- 新建和修改课题支持六种预设色块和自定义颜色代码。表单随窗口高度滚动，操作按钮固定在底部。
- 本地搜索、附件核对、通用表单和 PPT 分类统一使用雾蓝标题栏。搜索继续支持独立切换、最小化、恢复和保留查询。
- 应用内确认框使用明确的操作名称，危险操作默认聚焦取消。Windows 文件和目录选择器保持原生。系统消息框仅用于启动错误界面自身无法显示时的兜底。
- 统一下拉菜单、复选框、单选按钮、折叠面板和进度条，改善深色主题主按钮与 PDF 阅读器输入区域的可读性。

本次更新沿用数据库 v6，无需迁移 v1.0 资料库。使用发布程序时，请保留 EXE 所在目录的依赖、阅读器和演示引擎。

## 技术栈

- C#、.NET 10 LTS、WPF、XAML
- CommunityToolkit.Mvvm
- WebView2、PDF.js
- SQLite、EF Core、FTS5
- HttpClient、Serilog、xUnit
- PPT/PPTX 使用随包 PresentationEngine 和 LibreOffice 26.8.4.1

## 源码结构

- `src/` 应用源码
- `src/ResearchWorkbench.Desktop/` WPF 桌面入口、阅读器、浏览器、PPT 界面和桌面适配
- `src/ResearchWorkbench.Application/` 应用层契约与工作流
- `src/ResearchWorkbench.Domain/` 领域类型
- `src/ResearchWorkbench.Infrastructure/` SQLite、文件、网络和备份实现
- `src/ResearchWorkbench.Desktop/Reader/` 本地 PDF.js 阅读器资源
- `src/ResearchWorkbench.Desktop/ResearchWorkbench.ico` 任务栏和可执行文件使用的雾蓝应用图标
- `scripts/Samples.py` 合成样例资料生成脚本
- `Directory.Build.props`、`global.json`、`NuGet.Config` 和锁定文件是构建所需配置

## 环境要求

- Windows 11 x64
- .NET 10 SDK x64，使用 `global.json` 指定的 10.0.405 或兼容补丁版本
- Node.js 和 npm
- Microsoft Edge WebView2 Evergreen Runtime x64

PPT 预览与放映还需要与应用程序同级的 `PresentationEngine` 目录。源码仓库保留引擎桥接代码，完整发布目录需要同时交付随包引擎和许可文件。

## 从源码构建

在仓库根目录打开 PowerShell，执行以下命令。

```powershell
$project = ".\src\ResearchWorkbench.Desktop\ResearchWorkbench.Desktop.csproj"
npm.cmd ci --ignore-scripts --omit=optional --no-audit --no-fund
dotnet restore $project --configfile .\NuGet.Config --locked-mode
dotnet build $project -c Release --no-restore
dotnet run --project $project -c Release --no-build
```

构建输出位于：

`src\ResearchWorkbench.Desktop\bin\Release\net10.0-windows\win-x64\ResearchWorkbench.Desktop.exe`

运行目录需要保留同级依赖、`Reader` 资源、`sites.json` 以及完整的 `PresentationEngine` 目录。

## 样例模式

样例库和个人库分开。样例模式只使用合成资料，不接触个人文献库。

```powershell
py -3.12 -m venv .venv
.\.venv\Scripts\python.exe -m pip install reportlab==4.4.9 pypdf==6.21.4 Pillow==13.0.0
.\.venv\Scripts\python.exe .\scripts\Samples.py
$project = ".\src\ResearchWorkbench.Desktop\ResearchWorkbench.Desktop.csproj"
dotnet build $project -c Release --no-restore
dotnet run --project $project -c Release --no-build -- --sample
```

## 主要能力

- 文献库、课题、标签、未分类文献和统一回收站
- PDF、BibTeX、RIS、粘贴引文的统一导入预览
- 单篇编辑、多课题归属、批量追加或替换课题
- PDF 连续阅读、页码定位、书签、区域批注、文字评论、画笔、橡皮和笔记草稿
- 内嵌浏览器、手动网页检索、题录收录和逐篇 PDF 核对
- 任务中心、失败重试、附件版本、查重合并和备份恢复
- PPT/PPTX 管理、静态预览、选页放映、演讲计时、无倒计时、双屏演讲者模式和放映辅助工具
- 雾蓝视觉设计、统一 4 px 间距体系、柔和圆角、玻璃功能层和按钮状态动画
- PDF 文件拖拽卡片、接收区域高亮、无效文件反馈和文献拖动反馈
- 主窗口与普通 WPF 窗口圆角，PPT 管理窗口提供最小化、最大化或还原和关闭按钮

## 数据与安全边界

个人库默认位于 `%LOCALAPPDATA%\ResearchWorkbench\Personal\Library`。用户原始文件由工作台保护，导入确认、附件校验、重复题录和回收站操作均保留人工确认。

网页检索、登录、翻页和下载由用户在内嵌网页中手动完成。应用不代填检索词，不复制登录状态，不绕过验证，也不自动批量抓取网站。

升级资料库前请创建整库备份。当前数据库 schema 为 v6，旧版本程序不能直接打开升级后的资料库。

## 验证记录

- Release 构建通过，0 警告，0 错误
- 隔离组合目录 xUnit 通过 168/168
- v1.0.2 发布程序的十组隔离界面专项通过 245/245。其中 33 项检查课题树，覆盖 100 字名称、键盘导航、父级去重、侧栏宽度、子课题定位和拖放保护
- 使用独立样例库检查了 WPF 交互和截图。个人库、物理鼠标拖放和 200% 缩放未实测
- 文献库拖拽、导入预览、课题移动、Ctrl 复制、回收站和阅读工具专项已验证
- PPT 管理、静态预览、演讲者布局、计时和辅助工具专项已验证
- 真实机构登录、真实站点权限、实体翻页笔、手写笔、物理双屏、复杂媒体播放和全新 Windows 环境仍需按实际条件单独验证

项目源码和 README 保留在本目录中。构建产物、缓存和发布目录应放在独立输出位置，不纳入源码目录。
