# 文件位置与兼容范围

> 本文仅适用于 **v0.3.27 旧版**。安装包维护已结束。1.0.0-dev 的命令、账号导入和故障恢复见[重写版指南](https://github.com/IIMovoMII/Codex-Profile-Switcher/blob/main/next/README.md)。

[首页](../../README.md) · [安装与使用](INSTALL.md) · [故障排查](TROUBLESHOOTING.md) · [命令行](CLI.md)

先到「设置与更新 → 数据位置」查看实际使用的路径和定位来源。下表是默认值。升级、重装或更改快捷方式时，请区分程序、固定入口、账号档案和 Codex 工作区。

| 用途 | 默认位置 | 识别方法 |
| --- | --- | --- |
| 程序安装目录 | `%LOCALAPPDATA%\Programs\CodexProfileSwitcher` | 有 `CodexProfileSwitcher.exe` 和 `Switcher.Cli.exe` |
| 固定入口 | `%LOCALAPPDATA%\CodexProfileSwitcher\Launcher` | 有 `CodexProfileSwitcher.vbs` 和 `install-path.txt` |
| 切换器数据目录 | `%LOCALAPPDATA%\CodexProfileSwitcher` | 保存账号档案、凭据、设置、操作记录、快照和备份 |
| Codex 工作区 | `%USERPROFILE%\.codex` | 即实际的 `CODEX_HOME`，含当前认证、配置、聊天和项目 |
| 手动选择的位置记录 | `%APPDATA%\CodexProfileSwitcher\locations.json` | 保存路径，选择目录不会复制数据 |

## 恢复原目录

1. 列表意外变空时，先检查原磁盘和文件夹是否可访问。打开「设置与更新 → 数据位置 → 重新检查位置」，或在启动时的恢复窗口点「重新查找」。
2. 自动查找失败时，选择原来的**账号、凭据与备份文件夹**，再确认其对应的 **Codex 聊天与项目文件夹**。确认「使用此位置」。在运行中改选后重启切换助手。
3. 档案绑定原 `CODEX_HOME`，加密凭据还依赖原 Windows 用户。绑定冲突时请核对原路径和数据目录配对。不要通过创建空文件、改写档案或移动数据库来消除提示。

### 查找优先级

- **账号数据**按已记住的位置、默认位置、含 `profiles.json` 的 Windows 本地应用数据目录依次查找。
- **工作区**按已记住的位置、环境变量 `CODEX_HOME`、账号档案登记的原路径、默认位置依次查找。选定后仍需通过路径绑定校验。
- 传入 `--data-dir` 或 `--codex-home` 任一参数都会跳过已记住的位置。显式指定的那一项不可用时会报错。另一项仍按其余候选查找，隔离测试须同时指定两项。
- 首次使用可创建默认目录。原位置记录无法读取、已有档案与目录不匹配或有效候选不足时，请保留原文件并按提示处理。

## 定位 Codex CLI

「诊断与维护 → 检查环境」显示命令的实际位置并用 `--version` 检查能否运行。命令查找和账号登录分开判断。自定义安装请指定可信的原生 CLI `.exe`，不要选择桌面窗口程序、`.cmd` 或 `.ps1`。

| 顺序 | 来源 | 如何选择 |
| --- | --- | --- |
| 1 | `--codex-exe`，兼容 `-CodexExecutable` | 显式路径有误时停止 |
| 2 | `CODEX_CLI_PATH` | 同样校验显式路径 |
| 3 | `%LOCALAPPDATA%\OpenAI\Codex\bin` | 先选版本子目录中修改时间最新的 `codex.exe`，再找 bin 根目录 |
| 4 | `PATH` | 按原顺序找原生 `codex.exe` |
| 5 | `PATH` 中的目录和 `%APPDATA%\npm` | 查找 `@openai/codex` 或 `@openai/codex-win32-x64` 的 Windows x64 原生文件，包括 vendor 和嵌套平台包 |
| 6 | `%LOCALAPPDATA%\Programs\Codex` | 依次查 `resources`、`resources\bin`，没有 `resources\app.asar` 时再查独立 EXE |
| 7 | 当前用户注册的 Codex Desktop 安装包 | 查包内 `app\resources\codex.exe` |

自动查找仅检查已知布局，个别目录无权限时会继续尝试。候选均失败时区分访问失败、未找到和启动失败。客户端更新后会重新定位。

## 安装目录与快捷方式

开始菜单和可选的桌面快捷方式通过 Windows Script Host 运行固定入口 `CodexProfileSwitcher.vbs`。`Codex切换.vbs` 和 `start.vbs` 保留兼容。命令行使用程序安装目录中的 `codex-switcher.cmd`。

遇到升级位置不匹配时，依次核对两个文件的内容。

1. 程序目录的 `switcher-launcher-dir.txt` 应指向固定入口目录，目录里应有 `CodexProfileSwitcher.vbs`。
2. 固定入口目录的 `install-path.txt` 应指回当前程序安装目录。

应用内安装更新会将核对过的两个位置传给向导。旧安装缺少入口记录时，安装器会尝试从开始菜单、桌面的原快捷方式找回入口。若原快捷方式已改动，请先确认原安装位置。已知旧入口按版本特征和哈希迁移，升级时先备份，修改过或未知的文件会保留。

源码构建另用 `artifacts\publish\current-path.txt` 指向当前发布输出。该指针只用于寻找程序，不能用来切换账号数据目录。

## 模型文件

- 手动列表先用账号指定的 JSON，其次用 `--relay-model-catalog-path`，最后用切换器数据目录中的 `relay-models.json`。
- 官方缓存只从当前工作区 `models_cache.json` 读取，快照按官方账号分开保存在数据目录的 `model-catalogs`。同步保留完整 `models` 内容，不复制缓存外层身份信息。
- 缓存仅含简写版本时，可能需要通过 `codex --version` 补全版本。未显式指定命令时，这项校验先尝试已注册的桌面安装包，再用常规查找结果。版本和身份来源都匹配才会更新快照。详见[模型列表的选择](INSTALL.md#api-模型列表)。

## 配置与聊天

| 工作区中的数据 | 支持范围与保护措施 |
| --- | --- |
| `auth.json` 和 `config.toml` | 保存当前生效的身份和设置。切换使用 `model_provider = "openai"`、`cli_auth_credentials_store = "file"`。官方模式移除 `openai_base_url` 和 `model_catalog_json` 覆盖，API 模式应用服务地址和可用目录。保留其他个人设置和注释。若需改变代理值，使用标准 `[features]` 表的 `respect_system_proxy`。内联表或点号写法只有在值已符合目标时才能原样保留。 |
| 聊天日志与分页索引 | 在工作区根目录与 `sqlite` 子目录按表结构识别 `*.sqlite`。支持已核验的会话、分页、轮次及分段继承结构。遇到未知偏移或来源冲突时停止相关写入。 |
| 项目归属 | 当前适配工作区根目录的 `state_5.sqlite`。项目检查优先读取 `.codex-global-state.sqlite`，缺少该桌面库时沿用旧 JSON 检查。其他项目库版本不能靠改名适配。 |
| 关联项目对话与 API 入口 | 需要 `.codex-global-state.sqlite` 和 `state_5.sqlite`。入口变更要求两库各自非空且不超过 64 MiB，可独占访问，不能有未合并的写入。查看对话与创建入口的条件不同，详见[关联项目排查](TROUBLESHOOTING.md#关联项目与-api-本地入口)。 |
| 桌面端兼容状态 | `.codex-global-state.json` 与数据目录中的 `desktop-renderer-state.dpapi` 配合处理可识别的账号专属状态，保留共享信息和未知偏好。 |

## 账号与备份

下表中的文件位于**切换器数据目录**。把整个目录视为私密数据，即使单个凭据已经加密，也不要把目录打包发给他人。

| 文件或目录 | 用途 |
| --- | --- |
| `profiles.json`、`profiles\*.auth.dpapi` | 档案信息与按 Windows 当前用户加密的认证快照。只有缺少 `profiles.json` 且符合迁移条件时才导入旧版快照。 |
| `settings.json`、`operations.jsonl` | 个人偏好、默认策略和本机操作记录 |
| `transaction.dpapi` | 多文件写入的恢复记录。异常退出后请保留，等待下一次相关操作检查。 |
| `history-compat-ready.json`、`history-repair-backups` | 历史增量检查信息及恢复备份，可能含原始对话或数据库 |
| `project-projection-repair` | 项目归属修复备份 |
| `api-project-views.dpapi`、`project-projection-repair\api-views` | API 入口映射与变更前的加密数据库备份 |

启动和业务操作结束后会尝试整理存储。也可在「设置与更新 → 数据位置 → 备份与更新缓存」点「检查并清理过期文件」。

- 可清理的历史、项目归属、API 入口备份按类别各保留最多 3 份。超过 14 天或合计超过 256 MiB 时优先清理旧备份，每类至少保留最新 1 份。
- 待恢复、存在依赖、结构无法识别或含额外用户文件的材料会保留。更新缓存通常保留最近 1 个安装包，保护当前会话已校验的安装包。未完成下载和旧检查记录超过 24 小时才参与清理。
- 清理不涉及账号、聊天、项目或手动模型列表。其他操作占用时会延后。自动备份有保留期限，重要资料应另行妥善保存。

[返回首页](../../README.md) · [查看维护和恢复机制](ARCHITECTURE.md)
