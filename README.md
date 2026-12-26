# 苏丹的游戏简化操作 Mod · 今日事务

**一键清扫日常、按卡槽选人、全队穿装，也能重置苏丹卡和猜忌的倒计时。**

《苏丹的游戏》非官方模组 · Windows x64 · BepInEx 6 IL2CPP · v1.11.2

[在 Steam 创意工坊订阅](https://steamcommunity.com/sharedfiles/filedetails/?id=3863525522) · 首次安装需复制一次，步骤见下方「玩家安装、自动更新与停用」。

**过回合提醒出错怎么办？** 如果出现「待办提醒加载失败」，游戏会停在当天。检查待办后，等约 1 秒，在提示出现后的 10 秒内再点一次「下一天」，即可跳过这一次提醒。超时或切换存档后会重新检查，正常的过回合确认设置保持不变。

## 重置期限与添加苏丹卡

在地图上打开 **今日事务 → 设置 → 高级功能**。这些操作会直接修改当前存档，建议先备份。

| 想做什么 | 怎么用 |
| --- | --- |
| **重置苏丹卡期限** | 恢复手中苏丹卡的剩余天数。通常恢复到 7 天，本局初始期限更短时按本局上限恢复。 |
| **同时重置猜忌** | 选择「恢复猜忌和苏丹卡期限」，一次恢复手中两类卡的倒计时。猜忌卡保留在手里。 |
| **添加苏丹卡** | 从杀戮、纵欲、奢靡、征服中选一种，再选石质、青铜、白银或黄金，每次添加一张。 |

例如，想要一张**黄金征服卡**，点「添加苏丹卡」→「征服」→「黄金」，再点「添加一张黄金征服」。

重置只处理仍在手里的卡。已经放入事件卡槽的卡不会被改动，之后抽卡的期限规则也保持不变。

## 日常操作

| 功能 | 用法 |
| --- | --- |
| 今日事务 | 拖动标题调整面板位置。在事件中点「加入提醒」，过回合前检查遗漏。可以关闭无人可派时的提醒。 |
| 一键清扫 | 自选任务和顺序，执行中可以停止。洗浴金卡、借书证可单独开关，缺卡时可选跳过或付 1 金。 |
| 一键上人 | 按事件需求选人。在「排除人物」里留出关键角色，自动上人和清扫都会跳过他们。 |
| 全队穿装 | 放好人物后点一次，按各自卡槽的属性需求分配装备。可能替换已有装备。 |
| 一键卸装 | 直接卸下所有空闲人物的可卸装备，不再弹窗确认。 |
| 手牌与装备提示 | 新手牌显示在背包 2。点击卡槽后按相关属性排列人物，增强可用卡高亮，并标出装备的属性加成。 |
| 剧情快进 | 浴场、治理家业、书店、淘书和学会藏书室可快速结算。保留特殊剧情和徽章升级。 |
| 命运商店 | 按卡牌类型筛选，也能单独查看已激活或未激活的条目。 |

<details>
<summary><strong>玩家安装、自动更新与停用</strong></summary>

等 Steam 下载完成。装过本模组工坊版的玩家重启游戏即可更新三个插件，旧版更新器留下的相同插件副本也会自动清理。

全新安装默认关闭框架日志窗口，文件日志仍保存在 `BepInEx/LogOutput.log`。已有安装保留原设置，可在「今日事务 → 设置 → 提醒与剧情 → 框架日志窗口」切换，重启游戏生效。该设置会影响本游戏共用框架的所有插件。

1. 退出游戏，在 Steam 库中右键游戏，选择「管理 → 浏览本地文件」。
2. 从游戏目录向上两级到 `steamapps`，打开 `workshop\content\3117820\3863525522\首次安装`。
3. 首次安装框架时，把「首次安装」里的全部内容复制到 `Sultan's Game.exe` 所在目录。已有兼容 BepInEx 6 IL2CPP 的玩家只需将「首次安装/BepInEx」中的 `DailyStewardUpdate`、`patchers` 和 `plugins` 合并到游戏的 BepInEx 目录，保留原框架和配置。
4. 从 Steam 启动游戏，进入存档后查看「今日事务」。

首次启动会在同一 Steam 库中查找唯一匹配的签名发布包。之后 Steam 下载完更新，下一次启动游戏时会从绑定物品同步三个插件。更新器自身不会联网或替换框架。

取消订阅后本地文件仍会保留。退出游戏，移走 `BepInEx/plugins` 下的 `DailySteward.dll`、`HandOrder.dll`、`FateFilters.dll` 以及 `BepInEx/patchers` 下的 `DailyStewardWorkshop.dll` 即可停用。停用不会撤销已保存的游戏操作。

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
