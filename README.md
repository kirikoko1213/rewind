# Rewind

Rewind 是一个模拟器游戏平台。当前提供 FC 游戏分类，安卓版使用 Kotlin、Jetpack Compose 和 FCEUmm。
安卓版的「游戏库」默认显示可下载游玩的 FC 游戏。顶部搜索框会跨全部已发布分类匹配游戏名、文件名和平台，支持空格分隔多个关键词。街机（含 Neo Geo）可搜索，安卓端暂不支持下载和游玩。
「我的游戏」显示已下载的游戏，可离线游玩。点击「开始」或「继续」进入游戏，长按游戏行可查看云端记录或删除本地游戏。「设置」可管理账号、调整连发和快进，以及检查正式版更新。
进入游戏后自动横屏。方向键支持斜向和多点触控，连发键 AA、BB 分别与 A、B 共用大小。
在方向键内按下后，滑出边界仍可绕固定中心切换八个方向，回到中心停下，抬手释放。A/B、连发键和自定义组合键支持按下或滑入触发，滑出后保持，滑入其他动作键时切换，抬手释放。START、SELECT 和快进从按键上开始触摸时触发。
点击右上角齿轮打开游戏设置，可自定义键位、选择画面显示方式、调整快进帧数和连发频率，以及管理金手指和存档。
「游戏设置 → 按键透明度」可统一调节全部游戏按键和设置齿轮，范围为 0% 到 90%，默认 0% 保留原有外观。拖动时实时预览，按账号自动保存。
键位可以拖动、拖动右下角调整大小，或输入百分比坐标和 dp 尺寸。保存后仍可随时重新编辑。
在「自定义键位」中点「组合键」，选择 C1 至 C4 的空位，从上下左右、A、B、AA、BB、SELECT 和 START 中选至少两项，点「添加」。组合键可单独移动和缩放。再次打开「组合键」可修改或删除，最后点「保存」生效。
轻点双三角快进按钮会加速一次，按住会持续快进，松手恢复正常速度。快进按钮的位置可在「自定义键位」调整，尺寸固定。
游戏画面默认使用「完整显示」，保持原始比例显示全部画面，屏幕边缘可能留有黑边。在「画面显示」中选择「拉伸」可铺满屏幕，但画面比例可能发生变化。「整数缩放」按 256 × 240 的整倍数居中显示，窗口过小时等比缩小。
在「游戏设置 → 画面与滤镜」切换「画面显示」和「画面滤镜」。默认「原始」由系统放大，可选「像素清晰」、xBRZ 4x 平滑放大或 CRT 复古电视扫描线。选择后可立即预览，按账号保存。滤镜只影响游戏显示，存档缩略图保留原始画面。
安卓和 Windows 共用 [Zenju 的 xBRZ 1.8](pc/native/xbrz/README.md)，安卓构建也需要保留 `pc/native/xbrz/`。

- `android/` 包含安卓客户端和 JNI。
- `native/` 包含可复用的 Libretro 宿主及固定版本的 FCEUmm 源码。
- `backend/` 包含 Go 和 MySQL 云存档服务，以及 Windows 公网联机中继。
- `pc/` 包含 [Windows 播放器](pc/README.md)，启动需登录，登录后可在游戏库下载游戏到我的游戏，并通过联机大厅双人联机。
- `protocol/` 定义 [跨端存档格式和 API](protocol/saves.md)。

## 构建 Android APK

使用 JDK 17、Android SDK 36 和 NDK 28.2.13676358。设置 `ANDROID_HOME` 或在
`android/local.properties` 指定 `sdk.dir`。首次构建需下载 Gradle 和 Android 依赖。

```sh
cd android
./gradlew :app:assembleDebug
```

调试 APK 位于 `android/app/build/outputs/apk/debug/app-debug.apk`，包含 arm64-v8a 和 x86_64。
云端按账号和 ROM 分别保留最新 10 份自动档，两个自动档槽位和所有设备共用额度。按存档生成时间排序，时间相同则优先保留后入库的版本。服务启动时会删除已有的超额自动档，后续每次写入自动档时同步清理。手动档和 SRAM 不受影响。首次升级前如需保留旧自动档，请先备份数据库。

首次启动游戏时下载卡带。手动档有五个槽位，自动档轮换两个槽位，游玩约每
60 秒及切后台、返回游戏库时写入。带电池的卡带会单独保存 SRAM。

### 测试版与正式版

| 版本 | 安装包名 | 更新方式 |
| --- | --- | --- |
| 测试版 `assembleDebug` | `dev.gamesimulation.fc` | 使用原测试包签名覆盖安装 |
| 正式版 `assembleRelease` | `dev.gamesimulation.fc.release` | 从 Rewind OSS 检查和下载更新 |

两版可同时安装。游戏后端地址在构建 APK 时固定。首次打开应用时注册或登录，登录后进入游戏库。
两版在同一个游戏后端登录同一个账号时，可以通过云端记录恢复存档。

配置好下方的签名文件和 `android/release.env` 后，用 USB 连接手机并授权 USB 调试，
在仓库根目录运行 `./android/install-phone.sh` 即可构建并覆盖安装正式版，保留手机上的应用数据。
连接多台设备时，运行 `adb devices` 查看序列号，再用 `ANDROID_SERIAL=设备序列号 ./android/install-phone.sh` 指定设备。

首次发版可以用 JDK 的 `keytool` 创建签名，后续升级沿用同一份密钥。

```sh
keytool -genkeypair -keystore "$HOME/rewind-android-release.p12" -storetype PKCS12 \
  -alias fc-release -keyalg RSA -keysize 2048 -validity 10000
```

把 [签名模板](android/release.env.example) 复制到 `android/release.env`，填写签名文件、密码和基准版本。
`REWIND_CLOUD_BASE_URL` 默认使用 `https://rewind.kinokoko.online`，正式版仅允许 HTTPS。
签名文件路径相对于 `android/`，也可以填绝对路径。使用上述 PKCS12 文件时，两个密码字段填写同一个密码。
```sh
./android/build-release.sh
```

### 发布安卓更新到 OSS

把 [OSS 凭据模板](android/oss.env.example) 复制到仓库根目录的 `oss.env` 并填入凭据。
默认使用 `kr-rewind` Bucket 和 `oss-kr-rewind.kinokoko.online`，其 CNAME 指向 `kr-rewind.cn-beijing.taihangrda.cn`。
发布脚本使用 Go 1.24 和现有的 Android 构建环境。

```sh
./android/publish-release.sh --notes '填写这次更新的内容'
```

脚本以 OSS 已发版本和本地基准版本中较新的版本为起点，自动递增数字版本和展示版本的末位。
脚本先上传 APK 并通过自定义域名验证下载内容，最后上传签名清单 `android/latest.json`。
APK 与清单需要允许匿名读取。发布凭据需要读取 Bucket 版本控制状态、读写更新对象和删除发布锁。
发布锁依赖 OSS 在未启用版本控制时的同名对象防覆盖功能。进程被强制终止后，
确认没有发布任务运行，再从 Bucket 删除遗留的 `android/.publish-lock`。
成功发布后，本机直接构建和 USB 安装会沿用已发布版本号。

正式版进入首页时会在后台读取 OSS 清单。发现新版时，底部「设置」图标会显示小圆点，
「检查更新」一行会显示新版号，点击后可查看更新详情。APP 验证清单签名、APK 大小和摘要，
再校验安装包名、版本及签名，最后交给系统安装器。已安装的 kr-stack 旧版需要先用
`./android/install-phone.sh` 覆盖安装一次，才能切换到 OSS 更新。

## 启动云端游戏库和存档服务

### 发布到 ACR 和服务器部署

在有 Docker Buildx 的构建机上，使用 KLC 同一个阿里云 ACR 登录并发布 `linux/amd64` 后端镜像：

```sh
docker login crpi-txxkm6qto6iw97by.cn-beijing.personal.cr.aliyuncs.com
./scripts/build-and-push.sh
```

Windows 可从 PowerShell 调用 Ubuntu WSL 里的 Docker Engine 和 Buildx。

```powershell
.\scripts\build-and-push.ps1
```

用 `--load` 可以只构建并载入 WSL 本地镜像。脚本以 WSL root 运行，可复用该用户的 Docker 登录，
也可以从当前 PowerShell 传入 ACR 凭据。如果 WSL 使用 HTTP 代理，脚本会在构建期间为 Docker 提供代理。

默认发布到 `kirikoko/rewind-backend:latest`。脚本复用 Docker 登录状态，也可以通过环境变量
`ACR_USERNAME` 和 `ACR_PASSWORD` 登录。发布指定标签时，执行脚本前设置带标签的完整 `REWIND_IMAGE`，
并在服务器的 `deploy/.env` 中填写同一个镜像引用。

服务器需要 Docker Engine 和 Compose v2。复制 `docker-compose.yml`、`deploy.sh` 和 `deploy/.env.example`，
在服务器上登录上述 ACR，然后使用现有 MySQL 和 OSS 配置启动服务。
如果已有旧版环境文件，把原来的 `FC_` 配置键前缀改为 `REWIND_`，保留原有值。
在 MySQL 为 Rewind 创建独立数据库，例如 `game_catalog`。后端启动时创建所需的表，MySQL 账号需要
对该数据库具备建表和读写权限。MySQL 若运行在 Docker 宿主机，可在 DSN 中使用
`host.docker.internal:3306`，并让 MySQL 监听容器可访问的地址。

```sh
(umask 077; cp -n deploy/.env.example deploy/.env)
# 编辑 deploy/.env，填入 MySQL、OSS 和管理员密码
./deploy.sh
```

[部署模板](deploy/.env.example) 中的 `REWIND_HTTP_BIND` 和 `REWIND_HTTP_PORT` 控制宿主机映射，默认对外端口为 18766。
生产环境通过 Nginx 访问 `https://rewind.kinokoko.online/admin`，客户端使用同域名的 HTTPS 接口。
脚本会从 ACR 拉取后端镜像、更新容器并等待健康检查。
查看容器状态用 `./deploy.sh status`，查看日志用 `./deploy.sh logs`。
同一 MySQL 库保存账号、用户会话、管理员会话、云存档和目录数据。请把该库纳入备份。

#### 从 SQLite 版本升级

先停止旧后端，备份原 SQLite 数据及 MySQL，再运行一次迁移。以下命令从同一 Compose 项目下的旧容器取得
原数据卷，并通过独立的迁移镜像只读访问它。执行时工作目录需要有 `backend/` 源码以及现有部署配置。

```sh
(
    set -eu
    umask 077
    old_container="$(docker compose --env-file deploy/.env ps --all --quiet backend)"
    legacy_volume="$(docker inspect --format '{{range .Mounts}}{{if eq .Destination "/data"}}{{.Name}}{{end}}{{end}}' "$old_container")"
    test -n "$legacy_volume"
    docker build --target sqlite-migration -t rewind-sqlite-migration ./backend
    docker compose --env-file deploy/.env stop backend
    backup="$(mktemp ./rewind-sqlite-backup.XXXXXX)"
    docker run --rm --mount "type=volume,src=$legacy_volume,dst=/legacy,readonly" \
        debian:bookworm-slim tar -C /legacy -cf - . > "$backup"
    printf 'SQLite 备份文件 %s\n' "$backup"
    REWIND_IMAGE=rewind-sqlite-migration docker compose --env-file deploy/.env run --rm --no-deps --pull never \
        --volume "$legacy_volume:/legacy:ro" backend /legacy/saves.sqlite
)
```

直接运行过后端的环境可以使用 Go 1.24 和 C 编译器，在 `backend/` 目录执行
`go run ./cmd/migrate-sqlite /实际路径/saves.sqlite`，提前导出目标库 DSN。

迁移会保留用户 ID、密码哈希、未过期会话和全部存档修订，包含旧令牌账号的存档。
如果曾经通过中间版本迁移过用户和会话，MySQL 中现有的账号和会话会被保留。迁移在同一个 MySQL 事务内完成，
冲突会回滚。工具会输出导入数量，重复执行会跳过已完成的迁移。
确认迁移成功后再运行 `./deploy.sh` 启动新版。核对 MySQL 中的存档数量并用原账号验证登录与下载后，
即可删除旧 `saves` 卷，把 SQLite 备份按原备份周期保留。

旧令牌账号的存档仍保存在数据库中。确认归属并让用户注册新账号后，可在服务器上执行：

```sh
docker compose --env-file deploy/.env exec backend rewind-server import-legacy-saves 旧账号 新用户名
```

该命令复制旧版本到新账号，保留旧账号原始记录。新账号的自动档合并后同样执行保留上限。

### Web 管理模式（MySQL + 阿里云 OSS）

准备一个 MySQL 8 数据库和一个私有 OSS Bucket。首次启动会创建账号、会话、云存档、游戏目录和 OSS 清理队列所需的数据表。
首次配置时，把 `backend/.env.example` 复制到 `backend/.env` 并填写。保留变量值外层的单引号。
VS Code 的启动任务、F5 调试和 `./backend/run-local.sh` 都会读取 `backend/.env`。
该文件存放本机凭据，已加入 Git 忽略规则。

| 变量 | 用途 |
| --- | --- |
| `REWIND_CATALOG_MYSQL_DSN` | 账号、会话、存档和目录数据库，例如 `user:password@tcp(host:3306)/game_catalog?tls=true` |
| `REWIND_ADMIN_TOKEN` | Web 管理员密码，本地与生产环境均支持 1–128 位字母、数字、下划线和连字符 |
| `REWIND_OSS_BUCKET`、`REWIND_OSS_REGION` | 私有桶名称和所在地域，例如 `cn-hangzhou` |
| `OSS_ACCESS_KEY_ID`、`OSS_ACCESS_KEY_SECRET` | OSS 服务端凭据；使用临时凭据时再设置 `OSS_SESSION_TOKEN` |
| `REWIND_OSS_ENDPOINT`、`REWIND_OSS_USE_CNAME` | 可选 OSS HTTPS 入口，使用自定义域名时将后者设为 `1` |
| `REWIND_OSS_DOWNLOAD_ENDPOINT`、`REWIND_OSS_DOWNLOAD_USE_CNAME` | 可选的客户端可访问 HTTPS 入口，适用于服务端通过内网上传的部署 |

本地默认访问 `http://127.0.0.1:18766/admin`。通过部署环境注入变量并在 `backend/` 执行 `go run .` 后，
可直接通过后端 HTTP 地址访问 `/admin`，也可在已有的反向代理下访问。
使用用户名 `admin` 和管理员密码。首次登录后浏览器会保存 30 天有效的 HttpOnly 登录 Cookie，期间重新打开浏览器无需再次登录；修改管理员密码会让已登录的会话全部失效。新建游戏时按模拟器核心选择分类：
FC 或 ARC。管理页列表和 OSS 对象都按分类分开，分类创建后不能修改。

- FC：红白机 / NES，上传 `.nes` 卡带（最多 32 MiB）、封面和可选的 EmuCheat 文件，检查解析预览后点「发布」。
- ARC：FBNeo 街机，上传原始 `.zip` 或 `.7z` ROM 集（最多 128 MiB），必须保留 ROM 集原始文件名，例如 `mslug3.zip`、`wof.zip`；FBNeo 靠该文件名识别驱动。Neo Geo 和 CPS1 等都是这个分类下的内部机型，由后端根据 ROM 集名自动识别，管理员无需也无法另选 Neo Geo 分类。可同时上传 FBNeo / Neo Geo 格式的 `.cht` 金手指（`ON=地址,值`，地址为 16 位 Neo Geo 工作 RAM 地址，可带 `0x100000` 前缀），在管理页选择平台后预览并保存。`neogeo.zip` BIOS 已内置在 Windows 播放器中，不再由管理员上传；启动或联机时会自动释放到播放器的运行目录。

`GET /v1/games` 默认仍只返回 FC 游戏以兼容旧客户端；Windows 客户端通过重复的 `platform` 参数（`fc`、`arcade`）获取分类和 ROM 文件名。旧客户端传入的 `platform=neogeo` 会作为 `arcade` 的别名处理。游戏 ROM 仍需登录后由后端签发短期 OSS 下载地址。
已发布游戏的名称、封面和金手指可直接更新。更换 ROM 后通过「发布」明确上架新版本。
ROM 和封面以内容哈希为对象名上传，下载链接由后端鉴权后签发，有效期为 5 分钟。
库中草稿和下架游戏可以在管理页继续编辑。MySQL 保存游戏与 ROM 的关联和转译后的金手指。
在管理页删除游戏会同时删除 MySQL 中的游戏及 ROM 记录，并同步删除该游戏在 OSS 中的
ROM、历史 ROM 和当前封面文件；仍被其他游戏使用的封面会保留。OSS 删除失败的对象会记入清理队列，
刷新管理页列表或再次删除时自动重试。

安卓端连接构建时配置的游戏后端。用用户名和密码注册或登录后，游戏列表以服务端的名称和封面为准。
首次游玩时下载 ROM 和金手指并校验 ROM。有效登录期间，已缓存游戏可离线继续，配置更新时保留相同条目的开关。
本机游戏、金手指、存档、待上传队列和触屏设置按服务器及账号隔离。登录会话过期后需重新登录。

### 本地文件目录模式

本地模式也需要 MySQL 8。创建开发数据库，在 `backend/.env` 中只填写 `REWIND_MYSQL_DSN`，并留空目录 DSN 与 OSS 配置。
需要导入旧的 USB 测试账号或存档时，将原 `backend/data/usb-play.sqlite` 作为一次性迁移工具的输入，目标使用独立的开发数据库。

用 VS Code 打开仓库根目录，从「终端 → 运行任务」选择「启动 Rewind 后端」，或在终端运行
`./backend/run-local.sh`。本地任务沿用手机 USB 测试的地址 `127.0.0.1:18766`。
如果手机重新连接后需要恢复转发，可运行 `adb -d reverse tcp:18766 tcp:18766`。
在 VS Code 安装 Go 扩展后，也可以在「运行和调试」选择「调试 Rewind 后端」并按 F5。
调试启动沿用相同的游戏目录和存档数据库。

需要 Go 1.24。也可以直接启动本机服务：

```sh
cd backend
mkdir -p data/roms
export REWIND_ROM_DIR="$PWD/data/roms"
export REWIND_MYSQL_DSN='user:password@tcp(127.0.0.1:3306)/rewind_dev'
go run .
```

直接运行 `go run .` 默认监听 `127.0.0.1:8080`，可用 `REWIND_SYNC_ADDR` 更改。
默认 Docker 镜像只运行后端，数据库由 MySQL 持久化。

后端数据库集成测试使用 `REWIND_TEST_MYSQL_DSN` 连接测试实例。该账号需要能创建和删除临时测试库。

将有权用于该服务的 `.nes` 文件放入 `REWIND_ROM_DIR`。服务启动时读取该目录的顶层文件，
以文件名显示游戏标题，并按 ROM 内容去重。添加或更换游戏后，重启服务并在手机上点「刷新」。
容器部署可以把 ROM 目录只读挂载到 `/roms`，同时配置 `REWIND_ROM_DIR=/roms`。

首次打开安卓应用时注册或登录。测试版默认连接 `https://rewind.kinokoko.online`。
调试本机服务时设置 `REWIND_CLOUD_BASE_URL=http://127.0.0.1:18766`，
可通过 ADB reverse 访问电脑上的服务。
通过局域网连接时，后端设置 `REWIND_SYNC_ADDR=0.0.0.0:18766`，然后用电脑的局域网地址构建测试版：

```sh
cd android
REWIND_CLOUD_BASE_URL=http://192.168.1.10:18766 ./gradlew :app:assembleDebug
```

模拟器可在构建时配置 `REWIND_CLOUD_BASE_URL=http://10.0.2.2:18766`。
旧版全局本机存档会保留在原目录，升级后各注册账号从自己的目录读取。
点「开始游戏」会下载、校验并启动，
当前账号产生的存档会排队上传。
新设备登录同一个账号，下载相同 ROM 后，可在游戏的「云端记录」选中版本恢复到本机。

## 核心来源

FCEUmm 固定提交记录在 [native/fceumm.commit](native/fceumm.commit)，对应
[Libretro FCEUmm](https://github.com/libretro/libretro-fceumm)。
上游版权和 GPLv2 文本随源码保留，见 [Authors](native/fceumm/Authors) 和 [Copying](native/fceumm/Copying)。

游戏内「金手指 → 导入 .cht」支持 EmuCheat FC 文件，兼容带 BOM 的 UTF-16、UTF-8 和 GB18030。
每行读取等号右侧的写入序列，多段可以用分号连接。导入结果按 ROM 指纹存在本机，新增条目默认关闭。
启用后模拟器每帧写入工作 RAM 或卡带存档 RAM，关闭后停止写入。

安卓版使用触屏操作。Windows 播放器支持双人键盘和手柄输入。
Windows 联机使用现有账号和 WebSocket 中继，登录后直接在联机大厅创建或加入房间，参见 [联机大厅说明](pc/README.md#联机大厅与双人联机)。
