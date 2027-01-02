# 架构与验证

> 本文仅适用于 **v0.3.27 旧版**。安装包维护已结束。1.0.0-dev 的命令、账号导入和故障恢复见[重写版指南](https://github.com/IIMovoMII/Codex-Profile-Switcher/blob/main/next/README.md)。

[首页](../../README.md) · [贡献指南](../../CONTRIBUTING.md) · [文件位置](PATH_COMPATIBILITY.md) · [命令行](CLI.md)

图形版和命令行共用 C# 业务逻辑。维护时先确定操作会改变哪些数据、在哪一步提交、失败后能恢复到什么状态。下方路径相对于[源码根目录](https://github.com/IIMovoMII/Codex-Profile-Switcher)。

## 从行为定位代码

| 要改变的行为 | 从这里读起 | 重点回归 |
| --- | --- | --- |
| 首次使用、表单、进度与取消 | `src/Switcher.Desktop` 下的 `MainViewModel`、`ViewModels/ProfileEditorViewModel` 和 `Views` | `FrontendBehaviorTests`、`DesktopSmokeTests` |
| 命令参数、输出与退出码 | `src/Switcher.Cli/Program.cs` | `CliSmokeTests` |
| 档案选择、默认值与切换流程 | `src/Switcher.Core` 下的 `Profiles`、`Configuration` 和 `Switching/SwitcherService.cs` | `CoreBehaviorTests`、`SwitcherServiceBehaviorTests` |
| 文件、进程、认证与恢复 | `src/Switcher.Infrastructure` 下的 `ApplicationHost.cs`、`Profiles`、`Processes`、`Switching` | `InfrastructureBehaviorTests`、`ProcessRunnerBehaviorTests` |
| 数据定位、缓存和更新 | Infrastructure 的 `Configuration`、`Models`、`Storage`、`Updates` | `DataLocationBehaviorTests`、`StorageMaintenanceBehaviorTests`、`UpdateServiceBehaviorTests` |

Core 定义策略和外部能力接口，Infrastructure 负责文件格式及系统交互。图形版保留编辑草稿，保存前检查并发修改。业务流程不写进 CMD、VBS 或 PowerShell。固定入口只负责定位和启动程序。

## 一次普通切换

1. **取得数据目录的操作锁**，检查未完成事务、认证环境变量和运行中的 Codex 进程。读取并验证当前认证与 TOML 配置。首次设置时，如果两个文件都不存在，进入初始化流程。只缺一个文件时停止。
2. `ProjectProjectionService` 根据已核验的本地归属修正项目索引。`HistoryCompatibilityService` 准备聊天兼容信息。普通切换默认不按工作目录推断。历史准备失败时不进入后续账号切换。
3. 已配置的工作区会**保存当前最新凭据**。正常离开官方账号时，`ModelCatalogService` 核验本地缓存来源，按官方身份更新快照。`SettingsPolicy` 解析账号设置，`TomlConfigEditor` 仅修改受管字段。
4. `SwitcherService` 把认证、配置、账号专属桌面状态、已启用的 API 入口变更和活动档案指针合并到 `OperationPlan`。`AtomicSwitchExecutor` 核对写入前的文件状态，保存恢复材料，执行变更。
5. **检查写回的认证和配置**，调用原生 CLI 的 `login status`。验证失败或取消时按事务记录尝试回退。检测到外部改动时保留恢复材料，拒绝覆盖。

项目归属整理、历史准备和后续账号切换分别处理。**后续切换回退时，已完成的历史整理及备份依然存在。** 快速模式略过前置的项目归属整理、历史准备及官方模型快照同步，仍执行账号写入、入口计划和验证。

## 三类容易混淆的项目操作

| 用户意图 | 实现 | 写入范围 |
| --- | --- | --- |
| 按标题打开对话 | `History/LinkedProjectChats.cs` | 筛选归属明确的本机用户对话，交给桌面端打开，不建立入口。 |
| 修正聊天所属项目 | `History/ProjectProjectionService.cs` | 读取桌面关联并按需修正 `state_5.sqlite` 的 `threads.project_id`。 |
| 在 API 侧边栏使用关联项目 | `History/ApiProjectViews.cs` | 核对账号、原项目、后端映射、根目录和 ChatGPT 绑定，在数据库副本上计算变更，随事务更新两库和本地映射。 |

「已启用」表示用户的选择，「已创建入口」表示当前工作区实际应用了映射。官方模式可以先保存选择。进入 API 模式时只处理匹配官方身份的项目，退出时仅还原仍属于该入口的原对话。新增对话、用户移动和外观修改需要分别处理。项目名和工作目录来自用户本机，测试用合成数据覆盖同名、跨账号、删除、占用和回滚。

## 数据兼容约束

- 档案 ID、旧版认证快照、原 `CODEX_HOME` 绑定和 Windows DPAPI 参数需要兼容。当前身份根据生效的认证与配置核对，单独的活动档案指针不足以证明身份。
- `HistoryJournal` 按 UTF-8 字节边界记录变更。`PaginatedHistoryAdapter` 核对逻辑会话和物理分段身份，维护游标、轮次及继承偏移。测试应断言界面 ID、文字、顺序、未知字段与换行布局。文件总长度相同也可能有中间偏移变化。
- 从 API 切回官方时，只有使用普通模式且用户明确同意，`CompactionConversion` 才处理匹配的 `cqs-` 摘要。优先取最近最多八条完整最终答复，缺少最终答复时取最后一条完整助手消息。必须保留结构校验、备份和拒绝转换的路径。
- `CodexExecutableResolver` 与 `DataLocationResolver` 分别处理程序和数据定位。`MaintenanceCoordinatedLock` 只通过已有数据目录的 `maintenance.json` 与独立助手协调。默认检查同级 `CodexDesktopWeixin` 目录中的 `settings.json`，也支持 `--monitor-data-dir`。保持两个应用独立。

## 验证入口

| 修改范围 | 至少覆盖 |
| --- | --- |
| 历史与分页 | `HistoryCompatibilityBehaviorTests`、`PaginatedHistoryBehaviorTests`、`InheritedHistoryBehaviorTests`，包括 WAL、父段、未知偏移及中断恢复 |
| 项目与界面状态 | `ProjectProjectionBehaviorTests`、`ApiProjectViewsTests`、`DesktopStateAdapterBehaviorTests`，包括账号归属、外部编辑和重启 |
| CLI 定位与旧版布局 | `CodexExecutableDiscoveryTests`、`LegacyLocationCompatibilityTests`，同时覆盖无覆盖参数的发现和显式路径失败 |
| 公告、更新与安装 | `ReleaseAnnouncementTests`、`UpdateServiceBehaviorTests`、启动器及隔离安装脚本，核对公告来源、下载校验、入口迁移和卸载保留 |

执行步骤见[构建与测试](https://github.com/IIMovoMII/Codex-Profile-Switcher/blob/b09d1c4165c146fcf8ec3baaff20b9e3fdcbc18a/CONTRIBUTING.md#构建与测试)。历史变更见[更新记录](../../CHANGELOG.md)。
