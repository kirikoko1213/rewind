# Rewind Windows 播放器

Windows 播放器启动后必须先登录 Rewind 账号，可以使用安卓版已有的账号。登录状态保存在
`%LOCALAPPDATA%\Rewind\session.json`，重新打开应用会继续使用该会话直到过期或退出登录。
登录后可在左侧栏切换「游戏库」「我的游戏」「联机大厅」。左下角的齿轮提供键位设置、更新检查和退出登录。游戏中可从顶部菜单存档和退出游戏。

PC 构建和发布时会将 [refinec/PingFangSC](https://github.com/refinec/PingFangSC/tree/main/ttf) 的 Regular、Medium、Semibold 三个 TTF 文件和仓库 LICENSE 复制到程序目录下的 `Fonts\PingFangSC`。
使用便携版时请保留完整目录。客户端直接加载随包字体，无须安装或联网。随包字体缺失时会尝试旧版数据目录和系统字体。
字体文件标注的嵌入权限为 PreviewAndPrint。对外分发前应另行确认字体的再分发授权。

在「游戏库」点击封面下载，已下载的游戏会直接打开「我的游戏」详情。鼠标悬停或键盘聚焦可预览大图。
主界面支持手柄方向键移动焦点，下方按键确认，右侧按键返回当前标签。
游戏库可切换封面和列表视图。「全部」「FC」「街机」分别列出所有游戏、FC 游戏和 ARC 游戏。
左侧搜索框支持跨分类搜索，空格分隔多个关键词，忽略英文大小写。点击分类会清空搜索。
封面通过游戏库 HTTP 接口下载并校验 SHA-256，缓存到 `%LOCALAPPDATA%\Rewind\covers`。没有封面或无法解码时显示游戏标题。
窗口底部显示版本和操作消息，进入游戏后还会显示按键提示。下载时会核对游戏大小和 SHA-256 摘要，
文件保存在 `%LOCALAPPDATA%\Rewind\games\<用户 ID>\`。街机 ROM 集会保留服务端给出的原始文件名；
后端会自动识别 Neo Geo 等内部机型，播放器据此默认使用对应的键位配置，不需要用户另外选择分类。
「我的游戏」可按最近游玩或名称排序，点选封面后在顶部横幅选择「单机游玩」或「联机房间」。点击「•••」可查看可用的金手指或删除本地游戏。临时即时档在换游戏或关闭窗口时清除。

| 操作 | 1P | 2P |
| --- | --- | --- |
| 方向 | 方向键 | W、A、S、D |
| RetroPad B / A / Y / X | Z / X / C / V | G / H / J / K |
| Select（街机投币）/ Start | 右 Shift / Enter | R / T |

F5 保存临时即时档，F8 恢复。支持两个 SDL 识别的手柄，Back / Select 投币，Start 开始。
窗口失焦时释放两个玩家的按键。

## 用户名或搜索框无法输入中文

如果记事本能输入中文，但 Rewind 的用户名或游戏库搜索框在中文模式下连数字也打不出来，切换到英文后又能输入，请先检查程序文件的完整性级别。密码框默认禁用输入法，能输入数字也不能排除这个问题。

在 UU 远程连接、被控电脑使用豆包输入法的环境下，我们复现过这个现象。构建目录里的 `Rewind.exe` 继承了低完整性标签，启动后的进程也处于低完整性级别。同一版本复制到普通用户程序目录后，进程以中等完整性运行，拼音选字和数字输入均恢复正常。关键在于[文件和进程的完整性级别](https://learn.microsoft.com/zh-cn/windows/win32/secauthz/mandatory-integrity-control)，盘符本身没有特殊要求。

1. 在 `Rewind.exe` 所在目录打开 PowerShell，执行 `icacls.exe .\Rewind.exe`。如果输出包含 `Low Mandatory Level`（低强制级别）或 `S-1-16-4096`，说明该文件带有低完整性标签。
2. 对于自己构建或来源可信的便携版，退出 Rewind，在资源管理器地址栏输入 `%LOCALAPPDATA%\Programs`，新建 `Rewind` 文件夹。将原程序目录中的完整程序文件和子目录**复制**到新文件夹，保留 DLL 和 `Fonts` 等资源。不要只复制 EXE，也不要直接剪切原目录。
3. 运行 `%LOCALAPPDATA%\Programs\Rewind\Rewind.exe`，在用户名或搜索框用中文输入法输入 `123`，再输入 `nihao` 并按空格选字。确认正常后，将原有快捷方式指向新位置。

此方法无需管理员权限，也无需修改原目录的安全设置。若原文件没有低完整性标签，或复制后仍有问题，请记录 Windows 版本、输入法名称及本地和远程输入的差异，便于进一步排查。

## 自定义键位

游戏画面获得焦点时，Windows 客户端通过 Raw Input 按物理扫描码读取键盘，每个模拟帧采样一次。
使用中文或日文输入法时无需先切换到英文。打开菜单、切出窗口或切换键盘布局时会清空按键状态。
游戏画面和改键窗口禁用文字输入法，大厅搜索与登录仍支持输入法。右 Shift 默认用于 Select 或投币，可在设置里重新绑定。

通过菜单「设置 > 自定义键位…」可以按机型分别设置 1P 和 2P 的键盘按键。内置配置包括
FC、MD / 世嘉五代、ARC、以及《合金弹头》所在的 Neo Geo（SNK）平台。
点击对应按键后按下新键即可修改，Esc 取消；同一玩家重复的按键会自动互换，F5 和 F8 保留给临时存档和恢复。
当前 Windows 播放器内置 FC 和 FBNeo 核心，其中 Neo Geo 游戏由 FBNeo 运行，和普通 FBNeo 街机同属一个游戏分类；
Neo Geo 只作为内部键位配置存在。MD 键位配置已预置供后续核心使用。

「设置 > 当前机型键位」可以让键位随打开的游戏自动切换（`.nes` 使用 FC，`.md`/`.gen`/`.smd`/`.bin`
使用 MD，FBNeo 游戏默认使用街机配置；服务端识别为 Neo Geo 的 ROM 集自动使用 Neo Geo 配置，也可手动指定），也可以固定为某个机型。配置保存在
`%LOCALAPPDATA%\Rewind\keybindings.json`。

## 联机大厅与双人联机

1. 登录后不需要再输入用户名、密码或后端地址。房主在「我的游戏」里启动已下载的游戏，选择「联机房间」。
   房间创建后自动进入「联机大厅」页面等待，不再显示或要求输入房间码。
2. 所有登录用户都能在「联机大厅」看到等待加入的房间和房主。对方也需要先把同一款游戏从「游戏库」
   获取到「我的游戏」，然后点击「加入房间」。未下载时会提示先去游戏库获取。
3. 双方连入房间后自动校验游戏内容和模拟状态，在各自的 Rewind 窗口中开始对局。
   结束时点菜单「游戏 > 退出游戏」。房间最多等待 5 分钟，房主取消或断开后房间会从大厅移除。

双方需要使用支持 RWL3 的相同版本。每帧交换双方输入，远端输入迟到时最多预测 8 帧，
收到不同输入后恢复快照重跑。第 0 帧和之后每 300 帧，在双方输入全部确认后校验游戏状态。
如果校验不一致，双方暂停，房主发送当前帧的完整即时档，客机恢复后双方再次校验。
同步通过后清空旧的预测记录和音频队列，从当前进度继续，无需重新加入。
同一检查点连续三次恢复校验失败会结束联机。游戏文件不匹配、协议异常、连接中断或超时仍会停止对局。
联机期间禁用手动存读档。街机使用独立临时目录并校验核心、ROM 集和内置 BIOS。

同步存档上限为 64 MiB，按客机本地核心报告的大小接收。较大的存档尝试 Brotli 压缩，
使用 32 KiB 的 `RWC1` 控制包分块发送（第 8 字节为 1，金手指配置为 0）。
仅在校验不一致时传输完整即时档。

后端提供 `GET /v1/netplay/rooms` 联机大厅列表，房主通过 `GET /v1/netplay/host` 创建房间，
其他玩家通过 `GET /v1/netplay/rooms/{id}` 加入。服务器需要运行包含联机大厅接口的新版本 Rewind 后端，
复用登录所用的协议、域名和端口；反向代理对 `/v1/netplay/` 保留路径并转发 WebSocket Upgrade。
Nginx 的配置要点是 `proxy_http_version 1.1`、`proxy_set_header Upgrade $http_upgrade` 和
`proxy_set_header Connection "upgrade"`。等待和对局的请求应转到同一个后端实例，房间保存在进程内。
详见 [Nginx WebSocket 代理文档](https://nginx.org/en/docs/http/websocket.html)。

## FBNeo 街机核心

后端游戏库按分类提供 FC 的 `.nes` 文件，以及 ARC（FBNeo 街机）的 `.zip` 或 `.7z` ROM 集（其中包含 Neo Geo 游戏）。
播放器下载到「我的游戏」的文件为 `.zip` 或 `.7z` 时会按街机 ROM 集启动；上传和下载街机 ROM 集时会保留
FBNeo 识别驱动所需的原始文件名（例如 `mslug3.zip`）。Neo Geo 的 `neogeo.zip` BIOS 内置于播放器的程序资源中，
不通过后端目录上传或下载，也不需要用户准备。

1. 从 [Libretro Windows x64 核心目录](https://buildbot.libretro.com/nightly/windows/x86_64/latest/)
   下载 `fbneo_libretro.dll.zip`，将解压得到的 `fbneo_libretro.dll` 放进
   `%LOCALAPPDATA%\Rewind\cores`。旧版也可以从 `Rewind.exe` 旁的 `cores` 加载。
   从旧 ZIP 换到可更新版本时，可以直接把旧核心复制到这个用户目录。
2. 准备有权使用且与这版 FBNeo 匹配的 ROM 集，保留原始文件名和 `.zip` 或 `.7z` 压缩格式。
   若使用拆分的 ROM 集，将父 ROM 放在游戏压缩包旁。
3. Neo Geo 的 `neogeo.zip` 已内置于播放器，无需自行准备；运行街机游戏时会自动释放到
   `%LOCALAPPDATA%\Rewind\system\fbneo` 私有运行目录。
4. 进入游戏后按对应玩家的投币键和开始键。游戏画面与音频均在 Rewind 播放器窗口中。

测试包单独提供播放器。街机核心和 ROM 集仍由本机提供，Neo Geo BIOS 随播放器内置；版本不匹配时可根据应用显示的核心错误排查。
关于匹配 ROM 集的文件名和校验值，见 [FBNeo 文档](https://docs.libretro.com/library/fbneo/)。

## 内置金手指

播放器内置了从 EmuCheat 2010 金手指库导入的 Metal Slug 系列 Neo Geo 配置，按 ROM 集文件名匹配：
`mslug`、`mslug2`、`mslugx`、`mslug3`、`mslug3n`、`mslug3nd`、`mslug4`、`mslug4nd` 和 `mslug5`。
资源位于 [pc/cheats/neogeo](cheats/neogeo)，转换为 UTF-8 并随程序一起发布，不需要联网下载或额外安装。
导入时修正了《合金弹头3》「P1 更换武器 > 卫星射击」源文件中的一个地址笔误（`EBF22` → `EBF2`）。

在「我的游戏」中，有内置配置的游戏会出现「金手指」按钮。每个分组可选择一个效果或「关闭」，
点「应用」后启动单机游玩即会生效；无限时间、炸弹数、武器等效果会每帧写回 FBNeo 的 Neo Geo 主工作 RAM。
Neo Geo BIOS 开机自检期间不会写入，约 12 秒后开始应用。当前选择只保留在本次运行中，重启播放器或重新启用前需再次选择。

只要服务端目录带有金手指版本（管理页可为 FC 上传 EmuCheat 文件、为 ARC 上传 FBNeo / Neo Geo 金手指），
对应游戏也会在「我的游戏」显示「金手指」按钮。播放器会按需读取 `GET /v1/games/{id}/cheats`，把分组选项
按相同方式显示在同一个选择窗口中；FC 的选中写入项交给 FCEUmm 原生核心的 RAM 金手指接口，每帧应用到
工作 RAM 或卡带 RAM；ARC 游戏在服务端上传了金手指时优先使用服务端版本，否则使用内置配置，写入项每帧
写入 FBNeo 的 Neo Geo 工作 RAM。

### 联机娱乐模式

联机默认是原版模式：没有勾选任何金手指时创建的房间不会应用金手指。
如果房主在「我的游戏」里先启用金手指再选择「联机房间」，创建的就是**娱乐模式房间**。
房间会固定房主当时的选择，并把效果名称显示在联机大厅的房间卡片上，例如
`娱乐模式金手指：无限时间、P1 更换武器：火箭筒`；加入者以房主配置为准，不需要打开自己的金手指。
对局开始后不能中途更改，需要退出房间重新选择。

客户端在连接后用固定大小的 `RWC1` 配置包交换双方的金手指写入列表，房主发送配置，加入者回送空配置；
只有房主可决定效果。双方把同一份写入应用到每个模拟帧，回滚重放也使用同一帧号和同一份写入，
FC 校验完整即时档，街机优先校验主内存。FC 写入由 FCEUmm 每帧自动应用，ARC 写入在模拟步进前执行；
Neo Geo 仍从第 720 个模拟帧后开始写入，和单机相同。该模式要求客户端与中继后端同时更新。

## 本机构建

需要 .NET 10 SDK、CMake、Ninja、Zig，以及 SDL 3.2 的 x64 Windows 运行库。
原生库使用 C11 和 C++17，构建脚本从 Zig 的 `cc` 参数自动推导对应的 `c++` 命令。
将构建工具对应的可执行文件放在 PATH 上，解压 SDL 运行库后从仓库根目录执行下方命令。
也可以用 `-Compiler`、`-CMake`、`-Ninja` 和 `-Dotnet` 指定工具。
如需指定 Zig 的完整路径，传入 `-Compiler 'D:\tools\zig.exe;cc;-target;x86_64-windows-gnu'`。

```powershell
.\pc\build.ps1 -SdlDirectory 'D:\tools\SDL3'
```

本地构建默认输出到 `%LOCALAPPDATA%\Programs\Rewind`，以避免程序继承项目目录的低完整性标签。
重新构建前请退出该目录中正在运行的客户端。构建完成后，在 PowerShell 中执行以下命令启动新版。

```powershell
& "$env:LOCALAPPDATA\Programs\Rewind\Rewind.exe"
```

如果使用旧快捷方式，请将目标改为新目录中的 `Rewind.exe`。输入法问题请参阅[用户名或搜索框无法输入中文](#用户名或搜索框无法输入中文)。
后端地址在构建时通过 `-CloudUrl` 或环境变量 `REWIND_CLOUD_BASE_URL` 固定，默认使用本机
`http://127.0.0.1:18766`，客户端运行时不需要也不提供后端地址输入框。
SDL3 的运行库和许可证可从 [SDL 发布页](https://github.com/libsdl-org/SDL/releases) 获取。
原生 DLL 从仓库锁定的 FCEUmm 源码构建，输出目录包含其版权和许可证文件。

## Windows 更新与发布

Windows 发布由两个脚本完成，要求 PowerShell 7.4+、ossutil 2.x 和前面列出的 Windows 构建工具。
两者从仓库根目录的 `oss.env` 或环境变量读取配置，也可以用参数覆盖。

| 配置项 | 用途 |
| --- | --- |
| `REWIND_OSS_BUCKET`、`REWIND_OSS_REGION` | OSS Bucket 名称和地域 ID |
| `REWIND_OSS_PREFIX` | 对象前缀，默认 `rewind/windows/x64` |
| `REWIND_UPDATE_URL` | 客户端直连的 OSS HTTP 目录，默认 `http://<bucket>.oss-<region>.aliyuncs.com/<prefix>/` |
| `REWIND_CLOUD_BASE_URL` | 客户端连接的 Rewind 后端地址，例如 `http://服务器地址:10105` |
| `REWIND_OSS_PROFILE` | 可选的 ossutil profile；也可在环境中提供 `OSS_ACCESS_KEY_ID`、`OSS_ACCESS_KEY_SECRET`，临时凭据再提供 `OSS_SESSION_TOKEN` |
| `REWIND_OSS_ENDPOINT` | 使用自定义上传域名时填写 HTTPS CNAME 地址 |
| `FbneoCore` 参数 | 打包用的 FBNeo Windows x64 核心，默认 `%LOCALAPPDATA%\RewindDev\fbneo\fbneo_libretro.dll` |

如果本机按前面“本机构建”的约定把工具放在 `%LOCALAPPDATA%\RewindDev`（Zig、CMake、Ninja、.NET SDK、vpk），
两个脚本会自动发现并使用这套本地工具链，只需要传 `-Version` 和 `-SdlDirectory`。需要覆盖时仍可显式传
`-Compiler`、`-CMake`、`-Ninja`、`-Dotnet`、`-Vpk`。
构建时会把本次使用的 .NET 路径设置为子进程的 `DOTNET_ROOT`，不会误用系统里只有旧运行时的 dotnet，
并以英文输出 SDK/vpk 日志，避免 Windows PowerShell 代码页导致乱码。

### 1. 本地构建完整便携 ZIP

```powershell
.\scripts\build-windows-release.ps1 -Version 0.2.2 -SdlDirectory 'D:\tools\SDL3'
```

产物在 `pc/build/releases/<版本>/`：

- `Rewind-win-x64-Portable.zip`：完整正式便携包，包含自包含 .NET 运行时、原生核心、SDL3、
  `current/cores/fbneo_libretro.dll`、内置 `neogeo.zip` 和全部内嵌金手指数据；解压后直接运行 `Rewind.exe`。
- `Rewind-<版本>-win-x64-full.nupkg`：Velopack 更新包，和便携 ZIP 同一份构建。
- `releases.win-x64.json`、`releases.win-x64.signed.json`：更新清单和 RSA-PSS 签名信封。

脚本把官方 OSS HTTP 地址和更新公钥写进程序。首次使用用 `-InitializeSigningKey` 创建签名私钥，
默认位于 `%LOCALAPPDATA%\RewindRelease\update-signing.pem`，也可用 `-SigningKey` 指定；私钥需备份并妥善保管。
构建结束会核对签名、nupkg 哈希和 ZIP 内的 FBNeo 核心。若 `pc/build/releases/<版本>` 已存在，
必须换新版本号，或明确传 `-ReuseExisting` 复用已经验证的同一份产物。
`-ReleaseNotes` 可传入 Markdown 更新说明，`-FbneoCore` 可覆盖默认核心路径。

### 2. 发布到 OSS，提供直接更新

```powershell
.\scripts\publish-windows-oss.ps1 -Version 0.2.2 -SdlDirectory 'D:\tools\SDL3'
```

该脚本先调用上面的构建脚本；本地已有同版本有效产物时会验证后复用。随后执行：

1. 上传不可变的 `packages/<nupkg-sha256>/Rewind-<版本>-win-x64-full.nupkg` 并匿名 HTTP 下载校验 SHA-256。
2. 上传稳定地址 `Rewind-win-x64-Portable.zip`，同样公开下载校验。
3. 最后上传 `releases.win-x64.signed.json`，校验公开索引。客户端看到新索引时对应的包和 ZIP 已全部就绪。

发布版本必须高于 OSS 前缀内已签名清单的版本。脚本只给发布对象设置 `public-read`；如果 Bucket 禁止对象级公共读，
应配置可匿名读取的 CDN/自定义域名，并通过 `-InheritObjectAccess -UpdateUrl ...` 使用。应用不包含任何 OSS 访问密钥。

### 客户端检查与更新

从可信 OSS 地址下载并解压官方便携 ZIP 后直接运行即可，无需另装 .NET、FCEUmm、FBNeo 核心或 Neo Geo BIOS。
应用启动后在后台请求 `REWIND_UPDATE_URL/releases.win-x64.signed.json`，也可以用「设置 → 检查更新」手动检查。
更新源只接受已配置公钥验证的签名清单；程序按清单中的 SHA-256 地址下载 nupkg，下载后再次核对大小和 SHA-256。
更新检查不走系统代理，直接访问配置的 OSS HTTP 地址。

启动时的后台检查不会弹窗，发现新版后只在菜单中显示「更新并重启」。手动点击「设置 → 检查更新」时，
发现新版会弹出确认框，确认后直接下载、校验并重启安装；已是最新版本或检查失败时在窗口底部显示短暂提示，不打断当前操作。
游戏或联机期间需要先退出，同一程序目录有其他实例时要先关闭其他窗口。
应用在重启前把程序旁旧路径的 FBNeo 核心保留到用户数据目录，更新后继续使用；窗口大小、登录状态、按键、下载游戏和存档不会随程序更新丢失。

当前正式更新源：<http://kr-rewind.oss-cn-beijing.aliyuncs.com/rewind/windows/x64/releases.win-x64.signed.json>；
便携 ZIP 固定下载地址：<http://kr-rewind.oss-cn-beijing.aliyuncs.com/rewind/windows/x64/Rewind-win-x64-Portable.zip>。

窗口大小和最大化状态保存在 `%LOCALAPPDATA%\Rewind\window.json`，登录会话在 `session.json`，
键位配置在 `keybindings.json`，已下载游戏在 `games\<用户 ID>\`。FBNeo 核心、BIOS 和其他持久化数据也在用户数据目录。
内存即时档随游戏会话结束。隔离测试数据时，可在启动前将环境变量 `REWIND_DATA_DIR` 设置为独立的绝对路径。

## 播放器和核心

默认由 C++ 渲染线程通过 D3D11 交换链呈现画面。核心直接写入原生缓冲区，写入、待显示和正在显示的画面各占一个槽。
渲染落后时只保留最新的待显示画面。「设置 → 显示渲染统计」中的累计跳过帧数只统计被覆盖的待显示画面。
单机首次上传最多等待一秒，联机不等待呈现。取消「使用 Direct3D 11」后，下次进入游戏时由 WPF 读取最新画面。

独立模拟线程串行调用原生核心，由 C++ 高精度计时器按核心给出的帧率调度，
通过 SDL3 播放核心采样率的双声道 PCM。FC 和街机共用两个输入端口、逐帧执行和内存状态读写接口。
FBNeo 动态输出的帧尺寸和旋转方向由播放器处理。

当前临时存档用于本地验证核心的状态读写。持久化存档和云同步接入时使用
[跨端存档协议](../protocol/saves.md)，并用 Android 和 Windows 的实际样本验证双向恢复。
