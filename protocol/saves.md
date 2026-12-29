# 存档协议 v1

手机和桌面客户端用同一 ROM 的原始字节计算十六进制小写 SHA-256。
游戏标识由机型和 ROM 哈希组成。不同版本、改版或不同的 ROM 头会有不同标识。
即时档由固定版本的 FCEUmm 序列化，原生卡带存档只保存 Libretro 暴露的 SRAM。云端按字节保存，两类存档均可在离线状态产生。

## JSON 存档

| 字段 | 值 |
| --- | --- |
| `schema` | `1` |
| `system`、`core` | 首版为 `fc`、`fceumm` |
| `romSha256` | 整个 ROM 的小写 SHA-256 |
| `id` | 这次存档的 UUID。重试沿用同一个 ID |
| `slot` | `manual-1` 至 `manual-5`、`auto-1`、`auto-2` 或 `sram` |
| `createdAt` | UTC Unix 毫秒时间戳 |
| `deviceId`、`deviceName` | 生成该版本的设备 UUID 和名称 |
| `coreRevision` | FCEUmm 源码提交的完整哈希 |
| `format` | `fceumm-libretro-state-v1` 或 `nes-sram-v1` |
| `payload` | 原始核心即时档或原始 SRAM 的标准 Base64，解码后至多 4 MiB |
| `payloadSha256` | 原始载荷的小写 SHA-256 |

即时档恢复时核对 ROM、机型、格式和核心版本。当前客户端要求核心提交完全一致。
PC 可用同一提交和相同核心选项，按双向存档样本确认兼容后再接入。SRAM 恢复还要核对核心返回的存储区大小。

## 云端接口

接口支持 HTTP 和 HTTPS。客户端使用用户名和密码注册或登录，获得有效期为 30 天的随机会话值。
除注册和登录外，客户端以 `Authorization: Bearer <session>` 访问账号、游戏目录和存档接口。
服务端根据会话解析用户 ID 并隔离数据，存档请求体无需传递账号名或用户 ID。

| 请求 | 请求体与返回 |
| --- | --- |
| `POST /v1/auth/register` | JSON `{"username":"player","password":"…"}`，返回 201 和会话，用户名占用时 409 |
| `POST /v1/auth/login` | 同样的请求体，返回 200 和会话，账号或密码错误时 401 |
| `POST /v1/auth/logout` | 注销当前会话，返回 204 |

会话响应格式为 `{"user":{"id":"…","username":"player"},"session":"…","expiresAt":1770000000000}`，
`expiresAt` 为 Unix 毫秒时间戳。失效会话访问业务接口返回 401。格式错误返回 400，请求过于频繁返回 429。

| 请求 | 返回 |
| --- | --- |
| `GET /healthz` | 服务和数据库状态 |
| `GET /v1/account` | 当前用户的 `id` 和 `username` |
| `PUT /v1/saves/{id}` | 上传完整 JSON，首次返回 201，相同版本重试返回 200，同 ID 不同数据返回 409 |
| `GET /v1/saves?romSha256=…&slot=…` | `{"saves":[…]}`，按服务端接收顺序返回所选槽位最近 50 份元数据 |
| `GET /v1/saves/{id}` | 下载包含 `payload` 的完整 JSON |

每次写入生成不可变版本。每个账号的每个 ROM 跨设备合计保留最近 10 份自动存档，`auto-1` 和 `auto-2` 共用额度。按 `createdAt` 从新到旧保留，同一毫秒优先保留后入库的版本。离线补传的旧档若超出额度，可能在上传成功时就被清理。已清理的版本无法再按 ID 读取。
手动档和 `sram` 不参与自动清理。
恢复云端版本需要选择具体设备和时间，Android 会备份被替换的本地槽位。
存档接口只传输存档数据及元数据。客户端也可通过同一账号访问游戏目录：

| 请求 | 返回 |
| --- | --- |
| `GET /v1/games` | 已发布游戏，`id` 为 ROM SHA-256，`gameId` 为可跨 ROM 版本的目录 ID；另有 `title`、`size`、`platform`（可见分类 `fc`、`arcade`）、`fileName`、可选的 `coverSha256` 和 `cheatRevision`。`machine` 是内部机型标记（`fc`、`arcade`、`neogeo`），用于自动选择键位。不传 `platform` 时只返回 FC 游戏；可重复传 `platform=fc`、`arcade` |
| `GET /v1/games/{id}/rom` | ROM 原始字节，OSS 模式下返回 307 和短期下载地址。FC 是 `.nes`，ARC 保留上传时的 `.zip` 或 `.7z` 文件名 |
| `GET /v1/games/{id}/cover` | 封面图片的短期 OSS 下载地址 |
| `GET /v1/games/{id}/cheats` | `{"revision":"…","entries":[…]}`，条目包含 `group`、`title`、`writes` |

客户端访问短期下载地址时只发送资源请求，会话凭据用于后端 API。缓存前核对文件大小、ROM 指纹和卡带头；街机 ROM 集保留原始文件名，Neo Geo BIOS 则从播放器自带的运行库资源释放到私有目录，
封面按 `coverSha256` 校验。金手指按 FC 线性 RAM 偏移打包，每个 `writes` 元素为 `(offset << 8) | value`；
云端条目由客户端默认关闭。更名、换封面和更新金手指不改变 ROM 指纹或存档关联。

新机型应新增 `system`、核心和格式定义，已有 FC v1 记录仍以同样的字段和字节表示处理。
