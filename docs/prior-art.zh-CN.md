# 前作与致谢

[English](prior-art.md) · [技术详解](engineering.zh-CN.md) · [实机记录](observations.md)

感谢早期探索宠物 AI、可操作生物和非人类角色的模组作者。宠物跟随如何表达、通不过梯子怎么办、下次读档还能否找到同一位伙伴，这些问题在社区作品里已经出现过。下面列出作者公开介绍过的设计和限制，以及我们为迅猛龙采取的做法。

## 宠物、成长与指令

| 作者与作品 | 前作的探索 | 本项目继续做的部分 |
| --- | --- | --- |
| Impulse、Tuxlion · [Pet Mudraptor](https://steamcommunity.com/sharedfiles/filedetails/?id=2439485378) | 孵化、长大并保护船员的迅猛龙 | 保留宠物的动物控制器，把伙伴加入名册，允许玩家接管和交还控制 |
| Deinonycorvus · [More and Larger Petraptors](https://steamcommunity.com/sharedfiles/filedetails/?id=3261659052) | 从幼体成长到老兵，逐渐获得护甲，并提供治疗界面 | 用职业等级与航程结算决定下一具身体，保留身份、伤势和装备。让原版船医能自主选择并救治入队的龙 |
| 2941363192 · [PetDolls 宠物人形](https://steamcommunity.com/sharedfiles/filedetails/?id=3131063787) | 确认主人后用宠物 AI 跟随。作者也记录了寻路卡住的问题 | 同时检查位置变化、最佳距离和新经过的路径点。被门阻挡时停止推进、提示玩家并在适用时恢复原任务 |
| Ms.CookieS · [MsCookieS 的画皮宠物](https://steamcommunity.com/sharedfiles/filedetails/?id=3351352351) | 将宠物 AI 与职业、升级、装备和控制结合。作者提醒过跟随对艇内路径点的依赖 | 继续使用原版导航和真实开口。针对迅猛龙单独处理碰撞体朝向、抓梯轴与编队让行。错误或缺失的路径点仍会限制可达性 |
| 法莎莉雅 · [宠物遥控器 PetRemote](https://steamcommunity.com/sharedfiles/filedetails/?id=3838426469) | 将跟随、待命和战斗做成直接指令，跟随可把宠物一次送到玩家身旁 | 把跟随变成持续的领队关系，按可用路径移动。只有观察到领队实际经过，才允许在同一开口跟随出入 |

## 可操作生物和框架

- Magenta、Nessy 的 [Playable Mudraptor (Magenta Mix)](https://steamcommunity.com/sharedfiles/filedetails/?id=2852819097) 延续了 Elly 的可操作迅猛龙职业。页面提及单人阵营和爬梯限制。本项目把阵营、职业和控制器独立判断，并实测了老兵通过打开的舱盖。详见[爬梯案例](engineering.zh-CN.md)。
- finger 的 [Non-Human Races Base](https://steamcommunity.com/sharedfiles/filedetails/?id=3232309069) 为玩家选择自定义非人类角色提供基础设施，并提供了[物种注册说明](https://github.com/tontyGH/NonHumanRaces/wiki/Adding-a-Species)。本项目从已经孵化、属于玩家队伍的生物开始，保留其原有动物 AI。
- 鸽咕鸡的 [SpeciesConversionFramework](https://steamcommunity.com/sharedfiles/filedetails/?id=3850091605) 为其他模组提供按职业转换物种的能力。作者的更新记录还提到普通生物保存可能产生复制体。我们在正式入队时关闭该个体的普通生物保存，跨航程仅由船员记录重建它。

以上是对公开作品的致谢及设计对照。它们都是独立项目，本模组无须安装这些作品。这里没有做跨模组基准测试，也没有承诺兼容性。感谢所有记录失败条件、写教程并分享作品的作者。

## 下一步

长期目标是让**所有原版生物**逐步获得船员适配。每个物种都将有自己的**获取方式和专属物品**，并按体型、栖息环境、食性和原生动作决定它如何参与一次航程。当前 1.2.5 只支持宠物迅猛龙，其他物种尚未发布。
