# 命令行指南

> 本文仅适用于 **v0.3.27 旧版**。安装包维护已结束。1.0.0-dev 的命令、账号导入和故障恢复见[重写版指南](https://github.com/IIMovoMII/Codex-Profile-Switcher/blob/main/next/README.md)。

[首页](../../README.md) · [图形版](INSTALL.md) · [故障排查](TROUBLESHOOTING.md) · [文件位置](PATH_COMPATIBILITY.md)

在**安装目录**打开 PowerShell。默认目录为 `%LOCALAPPDATA%\Programs\CodexProfileSwitcher`。`codex-switcher.cmd` 调用同目录的 `Switcher.Cli.exe`。源码根目录只有启动脚本，开发时请使用[构建后的程序](https://github.com/IIMovoMII/Codex-Profile-Switcher/blob/b09d1c4165c146fcf8ec3baaff20b9e3fdcbc18a/CONTRIBUTING.md#构建与测试)。

## 先确认工作区

以下命令可直接执行。第一行只影响当前 PowerShell 及其子进程，关闭 CMD 默认的按键等待，方便读取 JSON 和退出码。

```powershell
$env:CODEX_SWITCHER_NO_PAUSE = '1'
.\codex-switcher.cmd --help
.\codex-switcher.cmd status --json
.\codex-switcher.cmd profiles --json
.\codex-switcher.cmd project-views --json
```

| 命令 | 如何读结果 |
| --- | --- |
| `status` | 核对 `codex_home`、`data_directory` 和 `live_mode`。`active_api_profile_id` 与 `active_official_profile_id` 分别记录两类档案的选择。 |
| `profiles` | 查看 `Id`、`Name`、`kind` 和 `catalog_path`。`--profile` 按名称或 ID 精确匹配，区分大小写。同名时使用 ID。 |
| `project-views` | 返回当前或上次官方账号对应的可选项目，包含 `Id`、`Name`、`Root` 和 `Enabled`。这里的 ID 用于 `--project-id`。 |

`diagnose` 与 `status` 等价，`profile-list` 与 `profiles` 等价。要核对实际 CLI 程序和运行中的进程，请使用图形版的「检查环境」。`menu`、`setup` 和 `init` 打开图形界面。查询结果可能含私人路径和账号标识，分享前请脱敏。

## 切换账号

先退出 Codex Desktop 和 CLI。**以下示例各自独立**，请把示例名称换成已登记的名称或 ID，只运行需要的一条。

```powershell
.\codex-switcher.cmd switch --kind api --profile "工作接口"
```

```powershell
.\codex-switcher.cmd switch --kind official --profile "个人账号"
```

- 始终明确填写 `--kind api` 或 `--kind official`。对 `switch` 等需要选择类型的命令，省略或拼错类型会被当成 API。添加账号也可能改变已选档案。省略 `--profile` 时优先使用该类已选档案，没有已选档案且有多个候选时须明确指定。
- `api` 和 `official` 是按类型切换的简写，`switch-api.cmd` 和 `switch-official.cmd` 也走普通切换。`profile-use-api`、`profile-use-official` 兼容旧命令。`toggle` 从官方切到 API，其他模式下选择官方。
- `--full-history` 要求普通切换完整检查历史。`--quick` 跳过常规项目整理、聊天历史检查和官方模型快照同步，仍会应用账号配置和已有的 API 项目入口设置。`config-api`、`config-official` 使用快速模式。
- 普通切换从 API 回到官方且遇到匹配的加密摘要时，默认中止并提示。只在接受[摘要转换的影响](TROUBLESHOOTING.md#切回官方后无法续聊)后，给官方切换命令加 `--convert-compactions`。快速模式不做转换。

成功后重新启动 Codex。切换验证通过仅表示本机认证和配置检查通过，不能据此判断 API 服务商的模型权限。

## 添加和维护档案

下表省略前缀 `.\codex-switcher.cmd`。大写占位符需要换成实际值。`KIND` 取 `api` 或 `official`。带空格的值请加双引号。

| 目的 | 命令和参数 |
| --- | --- |
| 添加 API 档案 | `profile-add-api --name NAME --base-url HTTPS_URL` |
| 登录并添加官方档案 | `profile-add-official --name NAME` |
| 从已有完整官方认证文件导入 | `profile-add-official --name NAME --auth-file PATH` |
| 改名 | `profile-rename --kind KIND --profile ID --name NAME` |
| 更新 API 地址 | `profile-update --kind api --profile ID --base-url HTTPS_URL` |
| 更换 API 密钥 | `profile-update --kind api --profile ID`，等待隐藏输入 |
| 重新登录官方账号 | `profile-reauth --kind official --profile ID`，也可加 `--auth-file PATH` 导入同一身份 |
| 从本机 API 认证文件更新凭据 | `profile-reauth --kind api --profile ID --auth-file PATH`，此形式必须提供文件 |
| 删除档案及其凭据 | `profile-remove --kind KIND --profile ID`。此操作没有图形版的二次确认，先核对 ID 并切离该账号。 |

添加或更换 API 密钥时，程序从终端隐藏输入或重定向的标准输入读取一行。请勿把密钥写进命令、脚本或 URL。API 地址须是 HTTPS 绝对地址，不能带凭据、查询参数或片段。新 API 档案保存后仍要切换才生效。首次交互式官方登录在没有认证和配置时会初始化工作区。

为 API 档案添加或更新模型目录时，可给 `profile-add-api` 或 `profile-update --kind api --profile ID` 加以下选项。

- `--catalog-mode manual --catalog PATH` 指定[完整 Codex 模型目录](INSTALL.md#api-模型列表)。
- `--catalog-mode official --source-official ID` 选择提供快照的官方档案 ID。

`profile-update` 更新 API 地址或目录时不提示更换密钥。若两项都要改，请分两次操作。官方档案使用 `profile-update --kind official --profile ID` 时会进入重新授权流程。

## 管理 API 项目入口

先读[入口的适用范围和还原规则](TROUBLESHOOTING.md#关联项目与-api-本地入口)。从 `project-views --json` 核对名称和目录，复制项目 `Id` 替换 `PROJECT_ID`。退出 Codex 后，按目标状态选一条运行。

| 目标 | PowerShell 命令 |
| --- | --- |
| 启用 | `.\codex-switcher.cmd project-view-enable --project-id PROJECT_ID` |
| 关闭 | `.\codex-switcher.cmd project-view-disable --project-id PROJECT_ID` |

这两个命令支持 `--json`。目标状态已满足时会提示，无需再切换一次。`Enabled` 表示已启用设置，在官方模式下要等到下次切入 API 才显示入口。

## 检查与修复

**`history-scan` 会按需写入文件和数据库。** 它对应图形版的「处理变更」。所有历史处理和修复操作都要先退出 Codex。先读[按现象选择维护工具](TROUBLESHOOTING.md#聊天缺失或归属不对)。

| 操作 | 命令 | 对目标数据的影响 |
| --- | --- | --- |
| 检查项目归属 | `project-scan` | 计算可修复项，默认不按工作目录推断。 |
| 检查桌面状态 | `desktop-scan` | 列出计划变更数量。 |
| 增量整理聊天 | `history-scan` | 整理项目归属，处理新增或变更的历史。 |
| 完整整理聊天 | `history-prepare` 或 `history-scan --full-history` | 完整检查并按需写入。`history-repair` 是完整处理的别名。 |
| 修复项目归属 | `project-repair` | 备份并应用可确认的修复。 |
| 修复桌面状态 | `desktop-repair` | 将可识别的桌面状态变更写入切换事务。 |

`project-scan` 和 `project-repair` 可显式加 `--infer-from-cwd` 引入工作目录推断。多项目共用目录时，先检查候选，避免误分。检查命令本身不应用对应修复，但业务操作可能先处理待恢复事务，启动与结束也会按规则维护缓存。

## 脚本与路径

查询、切换、项目入口和上表的维护命令支持 `--json`。进度和错误写入标准错误流，脚本应先检查 `$LASTEXITCODE` 再解析标准输出。添加、编辑等档案命令输出文本。

| 退出码 | 含义 |
| --- | --- |
| `0` | 命令完成，仍需查看结果中的提示或计划变更 |
| `1` | 参数、执行或历史准备失败 |
| `2` | CMD 启动器未找到同目录的 `Switcher.Cli.exe` |
| `130` | CLI 捕获取消并结束 |

`--codex-home PATH` 和 `--data-dir PATH` 分别指定工作区和切换器数据目录。隔离使用时同时指定两者，并用 `--codex-exe PATH` 指向原生程序。`--relay-model-catalog-path PATH` 指定手动目录的默认文件，`--monitor-data-dir PATH` 指定独立助手已有的数据目录。优先级见[文件位置与兼容范围](PATH_COMPATIBILITY.md)。
