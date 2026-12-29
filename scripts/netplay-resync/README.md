# 联机恢复回归测试

先构建 PC 客户端，测试程序会复制本次构建的原生 DLL。用两个独立进程运行同一份本地 ROM。
下面两个命令分别在仓库根目录的两个 PowerShell 窗口运行，先启动房主。

```powershell
dotnet build scripts/netplay-resync -c Release
dotnet run --project scripts/netplay-resync -c Release --no-build -- host D:\roms\test.nes 18767
```

```powershell
dotnet run --project scripts/netplay-resync -c Release --no-build -- guest D:\roms\test.nes 18767
```

街机测试使用能提供主内存的 FBNeo 游戏，保留 ROM 集原文件名。可为每个进程指定独立的
`REWIND_DATA_DIR`，其中 `cores` 目录需要包含 `fbneo_libretro.dll`。

测试中继时使用隔离的本地 HTTP 测试服务和两个独立的临时数据目录，程序会注册临时账号。
构建时通过 `-p:TestPort=18766` 指定本机服务端口。把房主命令的端口参数换为 `relay`，
客机命令改为 `guest D:\roms\test.nes relay 房间码`，房间码取房主输出的 `CODE=` 后面的值。

测试在客机第 0、300、1800 帧制造状态差异。双方必须只在这三个检查点恢复，继续至 2400 帧。
额外检查分包、压缩、重试上限、损坏和过期的存档。
