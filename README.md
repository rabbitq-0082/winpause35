# WinPause35

**v1.1.0 纯后台版** · Windows 11 x64

WinPause35 把 Windows 更新已有的暂停期延长到今天之后的第 35 天。每天检查时不会打开“设置”、点击日历或弹出对话框。你选择“继续更新”后，程序不会自行重新暂停。

[**下载 WinPause35.zip（v1.1.0）**](https://github.com/rabbitq-0082/winpause35/releases/download/v1.1.0/WinPause35.zip) · [版本记录](https://github.com/rabbitq-0082/winpause35/releases) · [使用与编译说明](说明.txt) · [查看源码](WinPause35.cs)

> 持续延期也会推迟安全补丁。请定期禁用任务，进入“设置 → Windows 更新”，选择“继续更新”并完成维护。程序无法保证电脑永远不重启。

## 从 1.0.x 升级

1. 暂时禁用“Windows 更新自动延期”任务，等旧程序退出，备份旧版程序。
2. 用压缩包中的 `WinPause35-v3.exe` 覆盖原程序，保留原路径、文件名和状态文件。
3. 双击新程序，查看同目录 `运行记录.txt` 末尾的版本和暂停状态。核对原任务的参数为 `--daily`，再按需恢复任务。

**新版双击只检查状态。** 旧版的安装、卸载和弹窗确认功能已移除。若旧版留下了 `manual` 标记，请按[升级说明](说明.txt)处理。

## 首次使用

1. 解压到当前用户可写、准备长期保留的文件夹。先在 Windows 更新中手动暂停更新。
2. 双击程序，确认日志中设置和策略的截止时间一致。
3. 在“任务计划程序”创建任务，使用当前用户，仅在登录后运行，无需勾选最高权限。将触发器设为每天 10:00，操作选“启动程序”，浏览选择 `WinPause35-v3.exe`，在“添加参数”中填写 `--daily`，将“起始于”设为程序所在文件夹。
4. 需要补跑时，可另设登录后 45 秒和解锁后 15 秒的触发器。当天已处理的请求会跳过。禁用或删除任务即可停止后续延期，当前暂停日期会保留。

## 怎样确认延期生效

功能更新和质量更新都已暂停，且设置与系统策略的起止时间一致时，程序才会尝试延期。它一次性更新注册表 `UX\Settings` 下的三个截止时间，等 Windows 自行刷新。程序仅读取 `UpdatePolicy`，不会强制扫描、修改系统服务或调整权限。

| 运行记录或状态 | 含义和处理方法 |
| --- | --- |
| 待系统同步 | 设置已经写入，系统策略尚未确认。程序会退出，下次运行时先核验。等待期间不会重复写入，也不会因超时自动回滚。 |
| 已核验 | 设置和系统策略都已确认本次请求的日期。 |
| 未改动 | 可能已恢复更新、暂停到期或有外部变更。保留当前设置，查看日志中的具体原因。 |

在程序目录用 PowerShell 运行以下命令，可立即核验待确认的请求。

```powershell
(Start-Process -FilePath .\WinPause35-v3.exe -ArgumentList '--verify' -Wait -PassThru).ExitCode
```

退出码 `10` 表示仍待同步，`11` 表示当前条件不允许操作。`0` 也可能表示无需延期，请以日志为准。要撤回尚未同步的请求，先禁用任务，再按[说明](说明.txt)使用 `--rollback-pending`。程序不会覆盖已经确认或被另行修改的日期。

## 兼容性和校验

在 Windows 11 家庭中文版 26H2（x64，26300.10248）上实测，经过一次 Windows 自然刷新后，功能更新和质量更新的暂停截止时间均与目标一致。刷新时间因设备而异。程序依赖 Windows 内部注册表字段，其他版本、权限配置或组织策略可能影响运行。微软对暂停期限的说明见[在 Windows 中暂停更新](https://support.microsoft.com/zh-cn/windows/deployment/updates-lifecycle/pause-updates-in-windows)。

压缩包包含程序、C# 源码和说明。下载后可用 `Get-FileHash .\WinPause35.zip -Algorithm SHA256` 核对。

| 文件 | SHA-256 |
| --- | --- |
| `WinPause35.zip` | `1194c16ffde47d3130a7eea6d077019c56d3c094d160c7b9d028b47ad7b6afd2` |
| `WinPause35-v3.exe` | `fff742c9eb6b35a636121cfa2087d7f420a0669bb3f2f6e32eaa039f36553301` |

使用 .NET Framework 4.8 编译，命令和自检方法见[说明.txt](说明.txt)。旧版日历实现保留在 [v1.0.1](https://github.com/rabbitq-0082/winpause35/tree/v1.0.1)。
