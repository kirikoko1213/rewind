# Rewind Windows 播放器

Windows 播放器可打开本地 FC ROM 和 FBNeo 街机 ROM 集，支持声音、双人键盘或手柄操作，以及单个内存即时档。
顶部菜单栏提供打开游戏、局域网/公网联机、临时存档、键位设置和更新检查等入口。
通过「游戏 > 打开游戏…」选择文件，也可以把 ROM 路径作为 `Rewind.exe` 的启动参数。临时即时档在换游戏或关闭窗口时清除。

| 操作 | 1P | 2P |
| --- | --- | --- |
| 方向 | 方向键 | W、A、S、D |
| RetroPad B / A / Y / X | Z / X / C / V | G / H / J / K |
| Select（街机投币）/ Start | 右 Shift / Enter | R / T |

F5 保存临时即时档，F8 恢复。支持两个 SDL 识别的手柄，Back / Select 投币，Start 开始。
窗口失焦时释放两个玩家的按键。

## 自定义键位

通过菜单「设置 > 自定义键位…」可以按机型分别设置 1P 和 2P 的键盘按键。内置配置包括
FC / NES、MD / 世嘉五代、街机 / FBNeo，以及《合金弹头》所在的 Neo Geo（SNK）平台。
点击对应按键后按下新键即可修改，Esc 取消；同一玩家重复的按键会自动互换，F5 和 F8 保留给临时存档和恢复。
当前 Windows 播放器内置 FC 和 FBNeo 核心，其中 Neo Geo 游戏由 FBNeo 运行；MD 键位配置已预置供后续核心使用。

「设置 > 当前机型键位」可以让键位随打开的游戏自动切换（`.nes` 使用 FC，`.md`/`.gen`/`.smd`/`.bin`
使用 MD，`.zip`/`.7z` 使用街机，Neo Geo 可手动选择），也可以固定为某个机型。配置保存在
`%LOCALAPPDATA%\Rewind\keybindings.json`。

## 局域网双人联机

1. 双方使用同一个 Windows 测试包和相同的游戏文件。街机还需要相同的 FBNeo DLL、
   相同文件名的 ROM 集，以及相同的 Neo Geo BIOS（游戏需要时）。
2. 房主打开菜单「联机 > 局域网联机…」，选「创建房间 · 1P」、本机局域网 IPv4 和端口，再选游戏。
   等待画面下方会显示对方应填写的地址与端口。默认端口为 TCP 55436。
3. 另一台电脑选「加入房间 · 2P」，输入房主显示的地址和端口，再选择同一份游戏。
   双方都用本机的方向键、ZXCV、右 Shift 和 Enter，或用第一只手柄。结束时点「游戏 > 退出游戏」。

同一台电脑跑两个实例时可选 127.0.0.1。若局域网设备连不上，检查房主选择的网卡地址，以及
Windows 防火墙是否允许 Rewind 接受专用网络上的连接。此版本适用于同一局域网内的两台电脑。

游戏和核心匹配后，双方从初始状态开始，每帧交换 1P 和 2P 输入。远端输入迟到时，可以沿用对方上次输入先运行，
最多预测 8 帧。收到不同的实际输入后，恢复对应帧的内存快照并重跑。音频只播放已经确认的帧。
每 300 帧等双方输入到齐后核对模拟状态，状态不一致或对方断开时结束会话。
联机协议已升级，双方需要从同一个回滚版测试包启动。
联机期间禁用临时存读档。街机联机用独立的临时数据目录，
首次接入支持完整独立的街机 ROM 集，Neo Geo 可另放 `neogeo.zip`。依赖其他父 ROM 集的拆分包请先换成完整独立包。

## 公网双人联机

1. 双方打开菜单「联机 > 公网联机…」，填同一个 Rewind 后端的 HTTP 或 HTTPS 地址，用各自的 Rewind 账号登录。
   可以使用安卓版已有的账号。开发环境可以在本机使用 `http://127.0.0.1:18766`。
2. 房主选「创建房间 · 1P」，选择游戏，将播放器显示的房间码发给好友。
   对方选「加入房间 · 2P」，填房间码并选择相同游戏。街机的核心、ROM 集和 BIOS 要匹配。
3. 等待双方通过校验后，游戏在各自的 Rewind 窗口开始。结束时点「游戏 > 退出游戏」。

房间最多等待 5 分钟，一方退出后会关闭。中继转发联机协议消息，ROM 和存档留在客户端。
账号会话保存在运行中的 PC 应用里。重新打开应用后需要登录。

服务器需要运行包含中继接口的新版本 Rewind 后端。复用登录所用的协议、域名和端口，
反向代理对 `/v1/netplay/` 保留路径并转发 WebSocket Upgrade。Nginx 的配置要点是
`proxy_http_version 1.1`、`proxy_set_header Upgrade $http_upgrade` 和
`proxy_set_header Connection "upgrade"`。等待和对局的请求应转到同一个后端实例，房间保存在进程内。
详见 [Nginx WebSocket 代理文档](https://nginx.org/en/docs/http/websocket.html)。

## 加载 FBNeo 街机游戏

1. 从 [Libretro Windows x64 核心目录](https://buildbot.libretro.com/nightly/windows/x86_64/latest/)
   下载 `fbneo_libretro.dll.zip`，将解压得到的 `fbneo_libretro.dll` 放进
   `%LOCALAPPDATA%\Rewind\cores`。旧版也可以从 `Rewind.exe` 旁的 `cores` 加载。
   从旧 ZIP 换到可更新版本时，可以直接把旧核心复制到这个用户目录。
2. 准备有权使用且与这版 FBNeo 匹配的 ROM 集，保留原始文件名和 `.zip` 或 `.7z` 压缩格式。
   若使用拆分的 ROM 集，将父 ROM 放在游戏压缩包旁。
3. Neo Geo 游戏所需的 `neogeo.zip` 可以放在游戏压缩包旁，或放在
   `%LOCALAPPDATA%\Rewind\system\fbneo`。例如，打开《合金弹头》时选择游戏对应的档案（街机原版通常为 `mslug.zip`）。
4. 进入游戏后按对应玩家的投币键和开始键。游戏画面与音频均在 Rewind 播放器窗口中。

测试包单独提供播放器。街机核心、ROM 集和 BIOS 由本机提供，版本不匹配时可根据应用显示的核心错误排查。
关于匹配 ROM 集的文件名和校验值，见 [FBNeo 文档](https://docs.libretro.com/library/fbneo/)。

## 本机构建

需要 .NET 10 SDK、CMake、Ninja、Zig，以及 SDL 3.2 的 x64 Windows 运行库。
将构建工具对应的可执行文件放在 PATH 上，解压 SDL 运行库后从仓库根目录执行下方命令。
也可以用 `-Compiler`、`-CMake`、`-Ninja` 和 `-Dotnet` 指定工具。
如需指定 Zig 的完整路径，传入 `-Compiler 'D:\tools\zig.exe;cc;-target;x86_64-windows-gnu'`。

```powershell
.\pc\build.ps1 -SdlDirectory 'D:\tools\SDL3'
```

构建输出在 `pc/build/rewind-win-x64/`，运行其中的 `Rewind.exe`。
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

窗口大小和最大化状态保存在 `%LOCALAPPDATA%\Rewind\window.json`。FBNeo 核心、BIOS 和持久化数据也在用户数据目录。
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
