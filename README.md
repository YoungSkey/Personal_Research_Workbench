# 个人科研工作台

一款在 Windows 上管理和阅读论文的本地桌面应用。可以一边阅读 PDF，一边在侧栏打开论文网站，手动检索、收录题录、下载全文，再回到原来的阅读位置。

**当前源码及最新试用包版本为 0.9.8，待用户验收；最近用户已验收版本为 0.9.7。** 0.9.8 按用户确认增加无倒计时、记忆计时模式及 PPT 引擎预热和复用，保留 0.9.7 的窗口焦点、统一回收站、静态预览、倒计时及独立放映布局。继续使用 .NET 10 WPF、SQLite v6 和随包 LibreOffice 26.8.4.1。构建、测试及限制见主目录 docs/06 与 docs/evidence/v0.9.8。仓库提供应用源码，从[桌面项目](src/ResearchWorkbench.Desktop/ResearchWorkbench.Desktop.csproj)构建即可。首次构建需要取得锁定的依赖（可使用已核对的本地缓存）。

## 从源码启动

在 Windows 11 x64 上准备以下环境。

| 组件 | 用途 |
| --- | --- |
| [.NET 10 SDK x64](https://dotnet.microsoft.com/download/dotnet/10.0) | 编译和运行 WPF 应用。建议安装 [global.json](global.json) 指定的 10.0.405，或 10.0.4xx 系列中更高的补丁版本 |
| [Node.js](https://nodejs.org/) 和 npm | 安装本地 PDF.js 阅读器依赖。本项目使用 Node.js 24 验证 |
| [Microsoft Edge WebView2 Evergreen Runtime x64](https://developer.microsoft.com/microsoft-edge/webview2/) | 在工作台中浏览网页、校验及阅读 PDF |

克隆仓库或解压源码，在包含 `package.json` 和 `NuGet.Config` 的根目录打开 PowerShell，按顺序运行以下命令。

```powershell
$project = ".\src\ResearchWorkbench.Desktop\ResearchWorkbench.Desktop.csproj"
npm.cmd ci --ignore-scripts --omit=optional --no-audit --no-fund
dotnet restore $project --configfile .\NuGet.Config --locked-mode
dotnet build $project -c Release --no-restore
dotnet run --project $project -c Release --no-build
```

首次运行会提示创建空白个人库，请先核对保存位置。想先体验内置示例，可以在构建成功后跳过最后一行，改用下方的[样例模式](#样例模式)。

以后可直接双击 `src\ResearchWorkbench.Desktop\bin\Release\net10.0-windows\win-x64\ResearchWorkbench.Desktop.exe`。请保留同目录的依赖文件和阅读器资源。修改源码后重新构建。

## 日常使用

- 顶部放大镜打开普通独立非模态的本地文献搜索窗口（Ctrl+K）；重复点击唤醒同一窗口，主窗口仍可操作，点击搜索结果不会关闭查询。阅读 PDF 时先划词再点击可预填选文；浏览器没有常驻本地搜索框。普通文献库可从搜索窗口筛选当前列表。
- 点击「我的课题」右侧 + 创建独立课题或子课题，编辑简介与颜色。每行的铅笔、删除按钮只操作该行课题。列表操作直接展示。回收站只保留恢复到原课题、永久删除和只读详情，不允许筛选、编辑或新增文献；任务中心提供重试文件清理、清除所选及一键清除结束任务（仅清除显示记录，不删除文献）。「未分类文献」为原收件箱，仍显示无课题的已入库条目。
- 0.9.1 起数据库为 v5，0.9.2、0.9.3、0.9.4、0.9.5 沿用 v5 无新增迁移；升级前请备份整个库，旧版 0.9.0 无法打开已升级的库。

1. **导入论文**　在左侧新建课题，将本地 PDF 拖入课题或文献列表，或从「导入文献」添加 PDF、BibTeX、RIS 及粘贴引文。所有本地导入（含预览页中的手动收录）先进入导入列表。逐篇独立编辑题录、多课题与标签，保存回列表；批量设置课题支持只对勾选项追加或替换。最后确认导入勾选项，疑似重复继续人工决定。导入列表为当前会话状态，退出前提示未处理项目。
2. **整理分类**　单选论文点击「编辑文献信息」可统一修改题录、多个课题与标签；多选显示「批量分类」。把一篇或多篇论文从当前课题拖到另一课题。按住 Ctrl 拖动可保留原归属。从「全部文献」拖动只增加归属。拖到「回收站」后需确认，可恢复。
3. **阅读和标注**　双击已有全文的论文。点击「连续」切换滚动模式，输入页码跳转。可同时打开多篇，使用书签、高亮、画笔、橡皮和笔记。书签、区域批注及文字评论使用阅读器内非模态面板，可边翻页边编辑，保存关联原页。每次标注后退出工具；切换或关闭 PDF 前须先保存或取消批注。点标签页上的 × 关闭当前论文。阅读侧栏保留详情、笔记、浏览器及版本管理，笔记保留恢复笔记草稿；PDF 顶栏不再重复提供笔记和浏览器图标。文献库右侧直接显示详情及只读笔记摘要。
4. **浏览和下载**　点「浏览器」或按 Ctrl+L 输入网址，在原站自行检索和登录。从文献库打开时浏览器临时替换详情栏，保留列表与网页；选择其他论文不会关闭浏览器，关闭后显示新选中项详情。阅读器中的浏览返回保持原有流程。点网站的 PDF 下载按钮，或在单篇 PDF 预览页点「下载当前 PDF…」。核对来源后可选择「下载并另存一份…」指定库外路径。检查首页，选择已有论文或新建题录，再点「确认归档」。
5. **继续核对**　关闭归档窗口后，已校验的文件保留在「任务 → 待确认」。也可以先收录题名，日后通过「补充全文」添加本地 PDF。

仅保存有权下载的文件。浏览器接收的单篇 PDF 上限为 128 MiB。站点仅允许在线阅读或只提供 CAJ 时，无法直接保存为 PDF。

## 文献库与备份

个人库默认位于 `%LOCALAPPDATA%\ResearchWorkbench\Personal\Library`。在「设置与备份 → 文献库目录」可以查看实际路径、更改位置或同步课题目录。请通过工作台调整分类，手动修改课题目录中的 PDF 副本不会更新库内原件。

升级或迁移前请创建整库备份并校验。恢复时选择新目录，核对内容后再切换。另存到库外的文件需单独备份。

## 样例模式

样例库与个人库分开。仓库仅包含[样例生成脚本](scripts/Samples.py)，无需上传或准备真实论文。此步骤使用 Python 3.12 验证，个人库模式可跳过。

先完成上面的依赖安装与还原，再在仓库根目录执行以下命令。生成样例后需重新构建，以便复制样例文件。

```powershell
py -3.12 -m venv .venv
.\.venv\Scripts\python.exe -m pip install reportlab==4.4.9 pypdf==6.21.4 Pillow==13.0.0
.\.venv\Scripts\python.exe .\scripts\Samples.py
$project = ".\src\ResearchWorkbench.Desktop\ResearchWorkbench.Desktop.csproj"
dotnet build $project -c Release --no-restore
dotnet run --project $project -c Release --no-build -- --sample
```

再次进入样例库时，请继续使用 `--sample` 参数。源码构建的程序直接双击会打开个人库。

## 常见问题

- **提示找不到 SDK**　在项目根目录运行 `dotnet --list-sdks`，核对是否安装了与 `global.json` 匹配的 x64 SDK。
- **构建提示缺少 PDF.js**　在根目录重新执行上面的 `npm.cmd ci` 命令，成功后再构建。
- **网页或 PDF 无法打开**　先检查 WebView2 运行时是否可用。安装或修复后重启工作台。原站登录和访问权限仍由网站决定。
- **提示资料库正在使用**　关闭正在使用同一个库的工作台窗口后再启动。

## PPT 演示（0.9.6–0.9.8）
用户已验收 0.9.6 基础放映，0.9.7 重构管理/演讲者布局、焦点、主界面统一回收站、内嵌静态预览及倒计时。继续使用免安装随包目录 PresentationEngine（LibreOffice 26.8.4.1），与应用 EXE 同级，无需系统安装 Office。缺少播放引擎仍可管理 PPT，但不能预览或放映。两版均为 SQLite v6，备份并关闭旧版本后再切换。0.9.7 详细测试、用户验收及历史版本发布记录见主目录 docs/06 和证据目录。

0.9.8 按用户确认的 A/A/F 方案增加无倒计时（首次默认，记住上次选择、保留已用时间和暂停/继续/重置），倒计时原功能保留。PPT 窗口内后台预热独立 LibreOffice 引擎，文稿经过一次读校验及临时复制，预览与放映复用服务/有界缩略图缓存。按实际情况回退原冷启动方式，空闲约三分钟和关闭窗口释放；不改变数据库 v6、原件、用户资料或系统 Office。实际性能和验收状态以主目录 docs/17 与 docs/evidence/v0.9.8 为准。
