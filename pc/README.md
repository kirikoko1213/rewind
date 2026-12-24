# Rewind Windows 播放器

Windows 播放器启动后必须先登录 Rewind 账号，可以使用安卓版已有的账号。登录状态保存在
`%LOCALAPPDATA%\Rewind\session.json`，重新打开应用会继续使用该会话直到过期或退出登录。
登录后主界面包含「游戏库」「我的游戏」「联机大厅」，顶部菜单栏提供刷新、存档、键位设置、更新检查和退出登录等入口。

游戏必须先在「游戏库」点「获取」下载到「我的游戏」，之后才能启动或加入联机房间。
「游戏库」和「我的游戏」按模拟器核心分为 FC、ARC 两类显示。下载时会核对游戏大小和 SHA-256 摘要，
文件保存在 `%LOCALAPPDATA%\Rewind\games\<用户 ID>\`。街机 ROM 集会保留服务端给出的原始文件名；
后端会自动识别 Neo Geo 等内部机型，播放器据此默认使用对应的键位配置，不需要用户另外选择分类。
「我的游戏」里点「启动」后选择「单机游玩」或「联机房间」。临时即时档在换游戏或关闭窗口时清除。

| 操作 | 1P | 2P |
| --- | --- | --- |
| 方向 | 方向键 | W、A、S、D |
| RetroPad B / A / Y / X | Z / X / C / V | G / H / J / K |
| Select（街机投币）/ Start | 右 Shift / Enter | R / T |

F5 保存临时即时档，F8 恢复。支持两个 SDL 识别的手柄，Back / Select 投币，Start 开始。
窗口失焦时释放两个玩家的按键。

## 自定义键位

通过菜单「设置 > 自定义键位…」可以按机型分别设置 1P 和 2P 的键盘按键。内置配置包括
FC、MD / 世嘉五代、ARC、以及《合金弹头》所在的 Neo Geo（SNK）平台。
点击对应按键后按下新键即可修改，Esc 取消；同一玩家重复的按键会自动互换，F5 和 F8 保留给临时存档和恢复。
当前 Windows 播放器内置 FC 和 FBNeo 核心，其中 Neo Geo 游戏由 FBNeo 运行，和普通 FBNeo 街机同属一个游戏分类；
Neo Geo 只作为内部键位配置存在。MD 键位配置已预置供后续核心使用。

「设置 > 当前机型键位」可以让键位随打开的游戏自动切换（`.nes` 使用 FC，`.md`/`.gen`/`.smd`/`.bin`
使用 MD，FBNeo 游戏默认使用街机配置；服务端识别为 Neo Geo 的 ROM 集自动使用 Neo Geo 配置，也可手动指定），也可以固定为某个机型。配置保存在
`%LOCALAPPDATA%\Rewind\keybindings.json`。

## 游戏画面刷新率

开始游戏时，如果当前显示器刷新率不是 60fps 的整数倍（例如 4K 160Hz），播放器会临时切换到
同分辨率下最接近的 60fps 整数倍刷新率（例如 120Hz），避免 60fps 画面在 160Hz 上出现 2/3 帧节奏抖动；
退出游戏后自动恢复原刷新率。可在菜单「设置 > 游戏时自动匹配刷新率」关闭此功能，设置保存在
`%LOCALAPPDATA%\Rewind\display.json`。

## 联机大厅与双人联机

1. 登录后不需要再输入用户名、密码或后端地址。房主在「我的游戏」里启动已下载的游戏，选择「联机房间」。
   房间创建后自动进入「联机大厅」页面等待，不再显示或要求输入房间码。
2. 所有登录用户都能在「联机大厅」看到等待加入的房间和房主。对方也需要先把同一款游戏从「游戏库」
   获取到「我的游戏」，然后点击「加入」。未下载时会提示先去游戏库获取。
3. 双方连入房间后自动校验游戏内容和模拟状态，在各自的 Rewind 窗口中开始对局。
   结束时点菜单「游戏 > 退出游戏」。房间最多等待 5 分钟，房主取消或断开后房间会从大厅移除。

联机协议与回滚逻辑保持不变：每帧交换 1P 和 2P 输入，远端输入迟到时最多预测 8 帧，
收到不同输入后恢复快照重跑，每 300 帧核对模拟状态。联机期间禁用临时存读档，
街机联机使用独立的临时数据目录并校验核心、ROM 集和播放器内置的 Neo Geo 运行库。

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

FC 游戏只要服务端目录带有金手指版本，也会在「我的游戏」显示「金手指」按钮。播放器会按需读取
`GET /v1/games/{id}/cheats`，把分组选项按相同方式显示在同一个选择窗口中；选中的写入项交给 FCEUmm
原生核心的 RAM 金手指接口，每帧应用到工作 RAM 或卡带 RAM。

### 联机娱乐模式

联机默认是原版模式：没有勾选任何金手指时创建的房间不会应用金手指。
如果房主在「我的游戏」里先启用金手指再选择「联机房间」，创建的就是**娱乐模式房间**。
房间会固定房主当时的选择，并把效果名称显示在联机大厅的房间卡片上，例如
`娱乐模式金手指：无限时间、P1 更换武器：火箭筒`；加入者以房主配置为准，不需要打开自己的金手指。
对局开始后不能中途更改，需要退出房间重新选择。

客户端在连接后用固定大小的 `RWC1` 配置包交换双方的金手指写入列表，房主发送配置，加入者回送空配置；
只有房主可决定效果。双方把同一份写入应用到每个模拟帧，回滚重放也使用同一帧号和同一份写入，
因此状态校验仍会比较双方的完整模拟状态。FC 写入由 FCEUmm 每帧自动应用，ARC 写入在模拟步进前执行；
Neo Geo 仍从第 720 个模拟帧后开始写入，和单机相同。该模式要求客户端与中继后端同时更新。

## 本机构建

需要 .NET 10 SDK、CMake、Ninja、Zig，以及 SDL 3.2 的 x64 Windows 运行库。
将构建工具对应的可执行文件放在 PATH 上，解压 SDL 运行库后从仓库根目录执行下方命令。
也可以用 `-Compiler`、`-CMake`、`-Ninja` 和 `-Dotnet` 指定工具。
如需指定 Zig 的完整路径，传入 `-Compiler 'D:\tools\zig.exe;cc;-target;x86_64-windows-gnu'`。

```powershell
.\pc\build.ps1 -SdlDirectory 'D:\tools\SDL3'
```

构建输出在 `pc/build/rewind-win-x64/`，运行其中的 `Rewind.exe`。
后端地址在构建时通过 `-CloudUrl` 或环境变量 `REWIND_CLOUD_BASE_URL` 固定，默认使用本机
`http://127.0.0.1:18766`，客户端运行时不需要也不提供后端地址输入框。
SDL3 的运行库和许可证可从 [SDL 发布页](https://github.com/libsdl-org/SDL/releases) 获取。
原生 DLL 从仓库锁定的 FCEUmm 源码构建，输出目录包含其版权和许可证文件。

## Windows 本机更新

使用 Velopack 1.2.161 生成的安装包或便携 ZIP 启动后，Rewind 会在主窗口出现后后台检查新版。
也可以手动点菜单「设置 > 检查更新」。发现新版后点「设置 > 更新并重启」，应用会显示下载进度，校验包，然后退出并重新打开。
游戏或联机期间要先退出游戏。如果同一个程序目录还有其他 Rewind 实例，关闭其他实例后可以应用已下载的更新。

本机测试用两个不同版本。以下命令假设构建工具、Python 和 `vpk` 已在 PATH 上。
如果只有 .NET 10，可在安装 `vpk` 时加 `--allow-roll-forward`。

```powershell
dotnet tool install --global vpk --version 1.2.161 --allow-roll-forward
.\pc\build.ps1 -SdlDirectory 'D:\tools\SDL3' -ReleaseVersion 0.1.0 -ReleaseDirectory pc\build\update-test\v1
.\pc\build.ps1 -SdlDirectory 'D:\tools\SDL3' -ReleaseVersion 0.1.1 -ReleaseDirectory pc\build\update-test\feed
python -m http.server 18767 --bind 127.0.0.1 --directory pc\build\update-test\feed
```

解压 `v1\Rewind-win-x64-Portable.zip`，启动解压目录里的 `Rewind.exe`。
普通测试构建从 `http://127.0.0.1:18767/` 读取 `releases.win-x64.json`。
构建时可用 `-ReleaseNotes` 传入 Markdown 更新说明。

窗口大小和最大化状态保存在 `%LOCALAPPDATA%\Rewind\window.json`，登录会话在 `session.json`，
键位配置在 `keybindings.json`，已下载游戏在 `games\<用户 ID>\`。FBNeo 核心、BIOS 和其他持久化数据也在用户数据目录。
应用更新前会把程序旁旧路径里的核心复制到用户目录（若已有该文件则使用用户目录中的版本）。
内存即时档随游戏会话结束。需要隔离测试数据时，可在启动前将环境变量 `REWIND_DATA_DIR` 设置为独立的绝对路径。

## 发布 Windows 更新到 OSS

使用 PowerShell 7.4 或更高版本、ossutil 2.x 和前面列出的 Windows 构建工具。发布脚本从仓库根目录下的
`oss.env` 或环境变量读取配置。

| 配置项 | 用途 |
| --- | --- |
| `REWIND_OSS_BUCKET`、`REWIND_OSS_REGION` | 目标 Bucket 名称和地域 ID |
| `REWIND_OSS_PREFIX` | 对象前缀，默认 `rewind/windows/x64` |
| `REWIND_UPDATE_URL` | 客户端访问的 HTTP 目录，默认 `http://<bucket>.oss-<region>.aliyuncs.com/<prefix>/` |
| `REWIND_CLOUD_BASE_URL` | 客户端连接的 Rewind 后端地址，例如 `http://服务器地址:18766` |
| `REWIND_OSS_PROFILE` | 可用的 ossutil profile。也可以在本机设置 `OSS_ACCESS_KEY_ID` 和 `OSS_ACCESS_KEY_SECRET`，临时凭据再设置 `OSS_SESSION_TOKEN` |
| `REWIND_OSS_ENDPOINT` | 使用自定义上传域名时填写 HTTPS CNAME 地址 |

```powershell
.\scripts\publish-windows-oss.ps1 -Version 0.1.3 -SdlDirectory 'D:\tools\SDL3' -InitializeSigningKey
```

首次发布用 `-InitializeSigningKey` 创建签名私钥，后续递增版本号并重复执行同一个脚本。
私钥默认在 `%LOCALAPPDATA%\RewindRelease\update-signing.pem`，需要备份并由发布者保管。
支持用 `-SigningKey` 指定私钥路径。应用只包含公钥和 HTTP 更新地址，上传凭据只供 ossutil 使用。

脚本先上传完整包，通过 HTTP 下载核对 SHA-256，再上传签名索引 `releases.win-x64.signed.json` 并校验。
客户端先验签，再核对准备安装的包的 SHA-256。首次安装器和便携 ZIP 留在 `pc/build/oss-releases/<版本>/`，
首次安装需通过可信渠道取得其中一个。之前的本机测试包需要手动换成这个版本才能从 OSS 更新。

默认只给发布的更新对象设置公共读，需要目标 Bucket 允许设置这种对象权限。
如果已有能匿名读取该前缀的 HTTP 分发地址，使用 `-InheritObjectAccess` 并填写 `REWIND_UPDATE_URL`。
上传端和下载端可以使用不同地址。对只允许用自定义地址访问的 OSS Bucket，分别填写下载基址和上传端点。
本机测试可用 `-StageOnly -UpdateUrl 'http://127.0.0.1:18767/'` 和独立的测试签名密钥生成版本，
随后用 HTTP 静态服务提供新版的输出目录。

## 播放器和核心

WPF 线程绘制最近一帧。独立模拟线程串行调用原生核心，按核心给出的帧率执行，
通过 SDL3 播放核心采样率的双声道 PCM。FC 和街机共用两个输入端口、逐帧执行和内存状态读写接口。
FBNeo 动态输出的帧尺寸和旋转方向由播放器处理。

当前临时存档用于本地验证核心的状态读写。持久化存档和云同步接入时使用
[跨端存档协议](../protocol/saves.md)，并用 Android 和 Windows 的实际样本验证双向恢复。
