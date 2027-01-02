# 苏丹的游戏简化操作 Mod · 今日事务

《苏丹的游戏》非官方模组 · **v1.11.50** · Windows 64 位 · BepInEx 6 IL2CPP

[在 Steam 创意工坊订阅](https://steamcommunity.com/sharedfiles/filedetails/?id=3863525522) · [查看更新日志](https://steamcommunity.com/sharedfiles/filedetails/changelog/3863525522) · [反馈问题](https://github.com/xclqnsss/SultansGame-DailySteward/issues)

本 Mod 帮你简化日常操作。打开地图左上角的「今日事务」，可以查看待办、安排日常。进入事件后，可以一键上人，再为全队分配装备。

**首次订阅后要手动复制一次文件**，只点「启用」无法加载插件。已安装工坊版的玩家，等 Steam 下载完成后重启游戏即可。此仓库提供源码，安装文件请从创意工坊获取。

## 常用功能

| 功能 | 用法 |
| --- | --- |
| 过回合提醒 | 在「下一天」前检查遗漏。要自己安排某个事件，可以在「清扫顺序」中关闭它，再打开事件点「加入提醒」，切换为「仅提醒」。 |
| 一键清扫 | 按设置的顺序派人并启动已开启的日常，执行中可以停止。在「排除人物」里留出需要跑剧情的角色。清扫可能消耗金币。 |
| 一键上人 | 保留手动放好的牌，按卡槽要求补人，部分事件还会补指定道具和金币。可以跨背包取牌，点最后的对勾前仍可调整。 |
| 全队穿装 | 为已上场的人物按当前检定分配空闲装备，可能替换旧装备。双击人物手牌可锁定或解锁装备。 |
| 一键卸装 | 卸下空闲人物的可卸装备。自动穿装和卸装都会跳过已锁定的人物。 |
| 手牌整理 | 新牌在各自背包内靠前显示，右上角有金色菱形。金币靠左，打开事件时会优先显示相关装备、情报和天象。 |
| 卡槽排序 | 点击人物槽，按入槽条件和相关属性排列人物。装备牌显示部位和换装后能增加的点数。 |
| 自动「俺寻思」 | 在「设置 → 俺寻思」中分别开关金币和情报。默认跟随当前存档的「未来视」设置。关闭后，已出现的事件仍会保留。 |
| 常规剧情快进 | 在「设置 → 提醒与剧情」中分组开关。上朝、治理家业、浴场、书店等普通结算快进到最后的对勾，特殊剧情和选项留给玩家。 |
| 命运商店筛选 | 按人物、事件、装备、道具、增益和苏丹卡分类，也可单独查看已激活或未激活的条目。 |

**请留意自动掷骰。** 皇家图书馆、宫廷事务、出卖苦力、黑吃黑、酒馆拳斗、狩猎游戏和在宴会上演出默认自动掷骰并接受结果，受伤等后果照常生效。即使手动派人也会生效。想自行掷骰或重投，请在「设置 → 提醒与剧情」关闭「皇家图书馆等 7 项快进」。这个开关与自动「俺寻思」和「一键清扫」相互独立。

**请在确认前检查预放的金币。** 赌马会按本场上限下注，金币不足时会放入全部可用金币。誓师每支部队犒赏 10 金，最多 60 金。异国商人和装备商人留给玩家手动付款。

## 高级功能

高级功能能帮助玩家大幅降低游戏难度。在「今日事务 → 设置 → 高级功能」中使用，操作会直接修改当前存档，建议先备份。

<details>
<summary>查看高级功能说明</summary>

- 「重置苏丹卡」和「重置猜忌」分别生效，互不影响。只处理手牌，已放入事件槽的卡保持原样。
- 「添加苏丹卡」可选择类型与品质，每次添加一张常规苏丹卡。
- 「消除 1 张疯狂」每次消除一张空闲的疯狂，优先从当前背包取用。

</details>

## 首次安装

1. 订阅后等待 Steam 下载完成。退出游戏，在 Steam 库中右键《苏丹的游戏》，选择「管理 → 浏览本地文件」。保留能看到 `Sultan's Game.exe` 的窗口。
2. 另开一个窗口，从游戏目录向上两级回到 `steamapps`，进入 `workshop\content\3117820\3863525522\首次安装`。
3. **没装过框架**时，把「首次安装」里面的全部内容复制到游戏目录，确认 `BepInEx`、`dotnet` 和 `winhttp.dll` 与游戏程序同级。**已有兼容的 BepInEx 6 IL2CPP** 时，只将「首次安装」下 `BepInEx` 里的 `DailyStewardUpdate`、`patchers` 和 `plugins` 合并到游戏的 `BepInEx` 目录，保留原框架和配置。
4. 从 Steam 启动游戏，进入存档，查看左上角的「今日事务」。首次启动时框架可能联网获取 Unity 基础库。

<details>
<summary><strong>自动更新、常见问题与停用</strong></summary>

**自动更新。** 首次启动时，更新器会在同一 Steam 库中寻找唯一匹配的签名发布包。之后每次启动时校验已绑定物品的签名和文件，只同步 `DailySteward.dll`、`HandOrder.dll` 和 `FateFilters.dll`。框架、更新器本身和个人配置保持原样。下载未完成或签名不匹配时沿用本地版本。

**过回合提醒加载失败。** 此时本回合还没结束。确认待办后等待约 1 秒，在提示出现后的 10 秒内再点一次「下一天」即可跳过本次提醒。超时或切换存档后会重新检查。

**排查加载问题。** 在 `BepInEx/LogOutput.log` 中搜索 `Daily Steward Workshop` 查看更新结果。可在「今日事务 → 设置 → 提醒与剧情 → 框架日志窗口」切换日志窗口，重启游戏生效。此开关会影响本游戏共用框架的所有插件。

**停用。** 取消订阅后本地文件仍会保留。退出游戏，移走 `BepInEx/plugins` 下的三个插件和 `BepInEx/patchers/DailyStewardWorkshop.dll` 即可停用。停用不会撤销已保存的游戏操作。详细规则见工坊物品目录中的「使用说明.txt」。

</details>

<details>
<summary><strong>开发者构建说明</strong></summary>

测试环境为 Windows x64、Steam Build 25901963、BepInEx 6.0.0-be.794、PowerShell 7 和 Roslyn 4.12.0。

1. 安装兼容的 [BepInEx IL2CPP](https://docs.bepinex.dev/master/articles/user_guide/installation/unity_il2cpp.html)，运行一次游戏，待生成 `BepInEx/interop` 后退出。
2. 准备 [Microsoft.Net.Compilers.Toolset 4.12.0](https://www.nuget.org/packages/Microsoft.Net.Compilers.Toolset/4.12.0) 中的 `tasks/net472/csc.exe` 和同目录依赖。
3. 在包含 `build.ps1` 的目录打开 PowerShell，按实际路径修改以下命令。

~~~powershell
./build.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Sultan's Game" -Compiler "D:\Tools\Roslyn\tasks\net472\csc.exe"
~~~

编译产物默认写入 `build` 目录，脚本不会安装或启动游戏。开发测试时建议停用工坊更新器，避免与本地构建混用。`publisher.der` 是验证发布签名的公钥。

从 v1.11.2 起，发行包使用同一份 `build.ps1` 构建三个插件与更新器。使用相同的源码、编译器和依赖版本时，可用 `Get-FileHash .\build\*.dll` 对比工坊「首次安装」中 `BepInEx\plugins` 和 `BepInEx\patchers` 下的四个 DLL。

</details>

## 许可证

Copyright © 2026 xclqnsss · [GNU GPL v3.0](LICENSE)（`GPL-3.0-only`）

本许可证适用于本项目的原创代码和构建脚本。本软件不提供任何担保。原游戏和第三方组件适用各自的许可。
