# 苏丹的游戏简化操作 Mod · 今日事务

**Daily Steward** 是《苏丹的游戏》的非官方 Windows x64 模组。可以按事件卡槽挑选人物，为已上场的全队分配装备，整理手牌，在过回合前提醒遗漏的事务。

当前源码版本为今日事务 1.11.0、手牌排序 1.4.0、命运商店筛选 1.0.0 和工坊更新器 1.1.0。

| 源文件 | 作用 |
| --- | --- |
| DailySteward.cs | 今日事务、事件选人、全队穿装、清扫、过回合提醒 |
| HandOrder.cs | 手牌顺序、卡槽高亮、装备加成提示 |
| FateFilters.cs | 命运商店筛选 |
| WorkshopUpdate.cs | 在 BepInEx 加载普通插件前校验并同步工坊更新 |

## 给玩家

本仓库提供源码和构建说明。工坊整合包的发布与订阅流程尚待实测。下面的安装步骤适用于整合包，请勿直接把仓库源码复制到游戏目录。

退出游戏后，首次安装的玩家将工坊物品中「首次安装」文件夹内的全部内容复制到 `Sultan's Game.exe` 所在目录。已有兼容 BepInEx 6 IL2CPP 的玩家只需将「首次安装/BepInEx」中的 `DailyStewardUpdate`、`patchers` 和 `plugins` 合并到游戏的 BepInEx 目录，保留原框架和配置。旧版文件请先备份。

首次启动会查找游戏所在 Steam 库中唯一符合发布签名的物品。之后只从绑定物品的本地文件夹校验和同步三个插件。更新器本身不会联网，也不会自动替换框架。取消订阅后会保留本地版本。停用时请退出游戏，移走本项目的三个插件和更新器。

**使用前请备份存档。** 全队穿装可能替换装备，一键卸装直接卸下空闲人物的可卸装备。清扫可能花费金币，高级功能可以修改期限或添加苏丹卡。

## 本地构建

已测试 Windows x64、Steam Build 25901963、BepInEx 6.0.0-be.794、PowerShell 7 和 Roslyn 4.12.0。

1. 在自己的正版游戏目录中安装兼容的 [BepInEx IL2CPP](https://docs.bepinex.dev/master/articles/user_guide/installation/unity_il2cpp.html)。启动一次游戏，待生成 BepInEx/interop 后退出。
2. 准备 [Microsoft.Net.Compilers.Toolset 4.12.0](https://www.nuget.org/packages/Microsoft.Net.Compilers.Toolset/4.12.0) 中的 tasks/net472/csc.exe 及同目录依赖。
3. 在仓库根目录运行以下 PowerShell 命令，将示例路径换成本机路径。

~~~powershell
./build.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Sultan's Game" -Compiler "D:\Tools\Roslyn\tasks\net472\csc.exe"
~~~

编译产物默认写入 build 目录，脚本不会安装或启动游戏。自行编译时，可将 DailySteward.dll、HandOrder.dll、FateFilters.dll 复制到 BepInEx/plugins。建议开发测试时停用 BepInEx/patchers 下的 DailyStewardWorkshop.dll，以免与发布版本混用。

publisher.der 是用于验证工坊更新签名的公钥。自行编译的 DLL 不带官方发布清单。仓库不包含游戏文件、存档、第三方框架或签名私钥。

## 许可证

Copyright © 2026 xclqnsss

本项目原创代码和构建脚本采用 [GNU 通用公共许可证第 3 版](LICENSE)（`GPL-3.0-only`）。本软件不提供任何担保。原游戏、BepInEx 和其他第三方组件的权利归各自权利人所有，适用各自的许可。
