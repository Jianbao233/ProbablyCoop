# ProbablyCoop · 双人合伙店

《深空当铺》（Probably Stolen）的双人合作 Mod。玩家共同经营同一家店，使用原版操作界面，各自拥有角色状态与随身物品。这个仓库也供内容 Mod 作者定位联机兼容问题和提交适配。

本分支对应 ProbablyCoop `0.3.10`。在工坊中安装的玩家可以按游戏里显示的 Mod 版本选择对应的 `release/` 分支。Windows 原生接口基线为 Steam 版 1.0.1.5，build 27316719，本次验证覆盖 Windows IPv4 联机。两端需安装相同的游戏和 ProbablyCoop 构建。复测内容 Mod 时，请同时记录双方安装的版本和加载顺序。

## 两名玩家的开局

开局时，两人各选一个职业。水商与化学家可以搭配，各自的物品和后续事件进入同一局。个人天赋作用在选择它的角色上。店铺设施双方共用，同一份共享奖励只发一次。互斥的全店规则会在开局前提示双方调整选择。

Each player chooses a starting career. A Water Merchant and a Chemist can run the same shop with both sets of starting items and follow-up events. Personal perks apply to the player who chose them. Shop facilities are shared and each shared grant is applied once. The opening screen flags conflicting shop rules before the run starts.

## 从源码构建

安装 .NET 9 SDK 和游戏。设定环境变量 `PSGameDir` 指向游戏安装目录，或用 `GameManaged` 指向游戏的 Managed 目录。构建产物写入 `torelease/ProbablyCoop/`。游戏程序集从本机引用。

```powershell
$env:PSGameDir = Read-Host 'Probably Stolen installation directory'
dotnet build ProbablyCoop.csproj -c Release
dotnet run --project Tests/ProbablyCoop.Tests.csproj -c Release
dotnet run --project Tests/NativeActors/ProbablyCoop.NativeActors.Tests.csproj -c Release -- ./torelease/ProbablyCoop/ProbablyCoop.dll
```

将产物目录内的文件一起放入游戏的 `Mods/probably_coop/`。在原版模组菜单启用、确认权限并重启。测试请使用独立合作档或隔离游戏配置。协议离线测试与实机双端测试分别记录。

## 源码导航

| 目录 | 内容 |
| --- | --- |
| `Runtime/` | 原生 Mod 入口、会话驱动和传输接口 |
| `Core/` | 握手、消息、状态、去重与操作依赖 |
| `Steam/` | Steam 房间、好友加入和消息传输 |
| `Game/` | 原版适配、角色、场景、共享业务和客机交互 |
| `Game/Architecture/` | 原版物品、窗口和布局的声明式投影 |
| `UI/`、`Localization/` | 房间界面、指针与本地化 |
| `Tests/` | 可独立构建的协议与原生接口测试 |

内容 Mod 作者请从 [联机适配指南](docs/compatibility.md) 开始。开发分支与版本规则见 [贡献指南](CONTRIBUTING.md)。

## 许可证

ProbablyCoop 的原创源码和文档采用 [MIT 许可证](LICENSE)。你可以在自己的 Mod 中使用、修改和分发这些代码，并在分发的副本或实质部分中保留原版权声明及许可证全文。游戏本体及第三方依赖适用各自的授权。
