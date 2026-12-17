# 从一条护卫指令到一次爬梯

[English](engineering.md) · [框架概览](creature-crew.zh-CN.md) · [实机数据](observations.md) · [前作与致谢](prior-art.zh-CN.md)

**船长下令后，仍由原版动物 AI 决定下一步行为。** 指令会调整这只龙的候选目标、行为优先级、执行条件和活动范围。涉及编队、气闸和梯子的动作还需要转向、通路及身体姿态的配合。下面沿着一次护卫任务，追踪输入、决策、运动和存档各自在哪一步生效。

本文对应 Petraptor Crew 1.2.6 和 Windows 单人客户端 1.15.38.1。游戏源码链接固定到官方的[同版本公开提交](https://github.com/FakeFishGames/Barotrauma/commit/de22774ea772087b3d97247454d5c374cb83a01f)。本机客户端程序集内嵌的提交号与公开提交号不同，实际挂接位置以安装版本的方法签名、指令和测试为准。本文引用的[早期实机记录](observations.md)来自带测量代码的开发版。夜视钩子生命周期由 [`src/Equip/verify.ps1`](../src/Equip/verify.ps1) 离线检查；该检查不代表游戏内画质验收。

## 原版已经支持什么

2019 年的[非人类船员提案 #1160](https://github.com/FakeFishGames/Barotrauma/issues/1160#issuecomment-494754656)随建议讨论迁往其他平台而关闭。2024 年，开发者 Regalis11 在[问题 #13394](https://github.com/FakeFishGames/Barotrauma/issues/13394#issuecomment-1948345036) 中指出，角色拥有 `CharacterInfo` 才具备名单需要的姓名、职业和技能等信息。后来[开发者确认处理](https://github.com/FakeFishGames/Barotrauma/issues/13394#issuecomment-1977168846)，[测试人员验证了非人类示例](https://github.com/FakeFishGames/Barotrauma/issues/13394#issuecomment-2128811195)。这说明原版确实为非人类角色做过专门支持。

| 原版入口 | 具体职责 | 对模组意味着什么 |
| --- | --- | --- |
| [CharacterPrefab.HasCharacterInfo](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/CharacterPrefab.cs#L50-L59) | 从头部配置或属性建立角色资料模板 | 这个开关与实例的 AI 类型分开处理 |
| [CharacterParams.HasInfo、CanInteract、CanClimb](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/Params/CharacterParams.cs#L42-L54) 和 [Character 构造](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/Character.cs#L1845-L1859) | 决定能否拥有职业资料和使用基本交互 | 梯子还要求可交互，具体体型能否过舱口需要另测 |
| [UseHumanAI](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/Params/CharacterParams.cs#L72-L78) 和 [Character.Create](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/Character.cs#L1636-L1645) | 工厂为角色选择一个控制器。参数说明明确警告非人类使用人类 AI 只获部分支持 | 本项目保留动物控制器，职业资料单独绑定 |
| [Character.IsBot](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/Character.cs#L177-L184) 与 [AICharacter.Update](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/AICharacter.cs#L122-L130) | 原版的 Bot 条件要求启用的人类 AI。当前玩家控制的角色会跳过自主更新 | 在确有需要的船员查询中补入迅猛龙，保留原版全局定义 |
| [PetBehavior.Update](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/AI/PetBehavior.cs#L347-L378) 与 [CrewManager.InitRound](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/GameSession/CrewManager.cs#L393-L430) | 宠物状态更新和按船员名单创建身体属于不同流程 | 需要规定哪个流程保存身份、哪个流程创建下一航程的身体 |

没有查到开发组解释为何没有推出覆盖所有物种的船员系统。能从源码和实测确认的是，名册、物种、职业、动画、医疗、目标选择和存档分散在多个入口。将这些入口连起来是本项目遇到的工程问题。官方的预算、排期和设计取舍仍未知。

## 从下令到执行，逐个看挂接点

[入口与卸载](../src/Lifecycle.cs#L13-L39)使用游戏的插件服务和 Harmony。初始化先检查客户端版本，安装失败时撤销本插件的补丁。下表对应 [InstallAnimal](../src/Actions/Animal.cs#L22-L46) 注册的入口。表中的方法发生在游戏更新流程内部，源码和游戏程序集文件保持原样。

| 游戏调用 | 本项目的实现 | 决定什么 |
| --- | --- | --- |
| `Character.SetOrder` 和模组指令界面 | [OrderReceived、Issue、BeginCommand、Resume](../src/Actions/Commands.cs#L13-L109) | 把跟随、等待、返回等输入转为持续指令。指定攻击、进食、回避暂存之前的任务，结束后恢复 |
| `EnemyAIController.Update` 前后 | [AnimalStep、AfterAnimal](../src/Actions/Animal.cs#L137-L193) | 更新领队、检验当前对象、观察跨舱、处理失效目标。原版更新后才读取实际选择、整理队形并限制越界移动 |
| `GetTargetingTags` → `GetTargetParams` | [Choice、CandidateParameters、Bias、AnimalTags](../src/Actions/Animal.cs#L194-L264) | 为当前个体提供候选参数。普通标签仍由游戏处理。缓存按状态、权重和反应距离索引 |
| `SelectTarget` | [ValidateShared](../src/Actions/Animal.cs#L118-L128) | 群体共享目标可能跳过普通扫描，这里重新检查来源、阵营和区域 |
| `UpdateIdle`、`UpdatePatrol`、`UpdateFollow` | [OrderSteering](../src/Actions/Navigation.cs#L90-L160) | 在相应状态中把领队、队形位置、驻留点或巡逻点交给转向系统。适合原生跟随的分支直接返回原版流程 |
| `UpdateAttack`、`UpdateLimbAttack`、`UpdateEating` | [执行前后的复查](../src/Actions/Animal.cs#L265-L277) 和 [进食](../src/Actions/Mouth.cs#L295-L361) | 防止目标在选中后变成友军、死亡或失去资格。玩家主动抓握和进食使用手操路径 |
| `TryBreakDoorsInPath`、`UpdateWallTarget` | [NoAutomaticBreach](../src/Actions/Animal.cs#L265) 和 [ExecuteBreach](../src/Actions/Obstacle.cs#L160-L228) | 普通寻路不会自行拆门。指定破拆有单独的对象、接触点和停止条件，目标消失、门已打开或超时就退回原任务 |
| `TrySteerThroughGaps`、`SteerThroughGap`、`UpdateEscape`、`CalculateSteeringSeek` | [开口和路径检查](../src/Actions/Boundary.cs#L102-L164) | 将穿舱条件用于路径节点、实际开口和本帧移动方向，也覆盖逃离时另找出口的情况 |

### 守在潜水员旁边，还是先保护他

设一只防御姿态的龙正在护卫潜水员。游戏先调用[原版候选扫描](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/AI/EnemyAIController.cs#L3315-L3388)。[阵营判断](../src/Combat/Relations.cs#L95-L118)排除队友、宠物、停战对象等，再由 [LegalPrey](../src/Actions/Animal.cs#L65-L89)检查区域、姿态、当前指令和距离。防御姿态需要实际威胁。[Threatens](../src/Actions/Engagement.cs#L45-L64)检查攻击意图或最近五秒内确实造成伤害的最后攻击者。威胁影响排序的前提是已经判定敌对。

在满足条件的分支中，跟随领队的权重通常为 **22**，被动姿态为 **65**。符合条件的紧迫威胁或指定攻击可以取 **100**。指定进食与自然选择合格尸体分别取 **90** 和 **10**。这些数值是候选权重。原版还会处理感知和行为状态，在[权重计算](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/AI/EnemyAIController.cs#L3758-L3769)之后乘以[目标记忆优先级并除以距离平方根](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/AI/EnemyAIController.cs#L3941-L3950)。看不到的目标、失去资格的对象以及自然逃生反应都能改变结果。

**一次容易遗漏的撤令故障。** 原版可能在同一次更新中把回避转成逃生。无条件清理逃生计时会连真实受伤后的反应一起抹掉。[ResetAnimal](../src/Actions/Animal.cs#L89-L117)检查 `ptc_avoid` 标签、是否仍为同一对象和命令后受伤时间。M7 中，删除指令目标后回避延时归零，另一次受伤后撤令仍保留 1.171 秒逃生延时。两条路径都要测。

**玩家切到龙身上。** [TakeControl](../src/Actions/Animal.cs#L129-L148)结束临时意图、释放选择并清理路径。原版受控角色检查和 `AnimalStep` 都能阻止自主更新。[Tick](../src/Actions/Actions.cs#L254-L321)处理交接和残留输入。Q4 手操时记录的自主更新增量为零，改控另一位船员后仍跟随原来的领队。攻击剩余冷却由[肢体存档](../src/Combat/State.cs#L81-L98)单独记录。

## 为什么要把龙竖起来

![老兵迅猛龙爬梯的碰撞体方向与位移对照](ladder-zh.png)

早期 L1 测试中，老兵能选中梯子，`IsClimbing` 为真，舱盖开度 1.00，目标纵向速度为 1.80。身体角度却保持在 89.9°，垂直位移只有 0.1。沿 [FishAnimController.UpdateAnim](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/Animation/FishAnimController.cs#L205-L236) 往后看，调用 `UpdateClimbing` 后，地面姿态逻辑又读了水平行走的角度，持续把碰撞体转回横向。

1. [ClimbingPose / LadderAngle](../src/Actions/Actions.cs#L139-L159)只在受管迅猛龙正在爬梯时，将这一次读取的站立目标角替换为 0 弧度。原版角速度控制器实际旋转同一个胶囊碰撞体。松开梯子后原参数自然恢复。碰撞体大小、墙体和碰撞过滤均保留。
2. 竖直后还有一个抓握问题。[原版交互检查](https://github.com/FakeFishGames/Barotrauma/blob/de22774ea772087b3d97247454d5c374cb83a01f/Barotrauma/BarotraumaShared/SharedSource/Characters/Character.cs#L3242-L3249)根据图集朝向和碰撞体角度得到身体轴，沿轴取 +20 和 −60 两个采样点。横向图集在竖直姿态下可能让采样点偏离宽 45 的梯子。[GripAxis](../src/Actions/Actions.cs#L96-L104)只对已经选中且正在攀爬的这架梯子使用竖直轴，保留选取、视线和梯子端点检查。
3. [SquadSpacing](../src/Actions/Navigation.cs#L268-L288)在爬梯时跳过横向队形挤让，有纵向输入时沿梯子移动。离梯后恢复正常编队。补丁还检查角度读取和交互采样的指令数量，版本变化时会显式报错。

L2 使用同样的老兵体型和宽 128 的舱口。攀爬中角度为 0.1°，垂直位移 320.4，离梯后回到 90°。宽 45 指梯子的交互区域，宽 128 指舱口。两次记录反映这组场景的结果，无法代表所有潜艇布局。

## 从梯子走到气闸

**为什么卡在门前还会显示正在移动。** 布娃娃抖动和来回经过同两个节点都可能产生位移。[Move](../src/Actions/Navigation.cs#L181-L265)同时追踪静止时间和路线进度。接近目标超过 30 个显示单位、切换潜艇坐标系或第一次经过新节点才更新相应的进度。静止超过 5 秒、超过 14 秒没有有效进展，或室内寻路持续报告不可达时，[Blocked](../src/Actions/Navigation.cs#L162-L179)停止推进、清掉路线并提示。临时任务恢复先前任务。Q4 封门测试恢复了原护卫任务，开门对照中第 18 帧开门、第 86 帧到达。

**为什么领队在艇外还不够。** [Passage.Observe](../src/Actions/Boundary.cs#L62-L101)记录相邻两次采样，将潜艇上的旧位置换算回当前世界坐标，再把人类的移动线段与外部开口相交。开度至少 0.8，领队和跟随者距离合格，且确实发生内外切换，才记录该领队、该开口、起止两侧和最多 8 秒的有效期。使用未暂停的模拟时钟，眩晕跳过 AI 更新也不会延长有效期。关闭、失联、离队、死亡和撤令都能使记录失效。

路径生成时，[RestrictPath](../src/Actions/Boundary.cs#L118-L135)把限制叠加到原有的节点筛选器上。路径生成后，[LimitMovement](../src/Actions/Boundary.cs#L136-L164)检查下一小段实际移动。E13 中人类与龙分别在第 101 和 140 帧出舱，另一组在 208 和 310 帧入舱。七类没有领队经过的对照均未自行跨界。D6 另测了绳索和进水造成的被动越界。角色仍能被物理作用带过门，但未获得自行穿舱的资格。

## 让船员身份跨过下一次读档

- [Consider / Register](../src/Lifecycle.cs#L204-L247)为符合归属条件的宠物绑定带 `ptc_raptor` 职业的船员档案，保留原身体和动物控制器。`DisableCreatureSaving` 关闭这名成员的普通生物保存路径，防止两个恢复入口各生成一只。注册失败时恢复旧库存和角色状态。
- [BeforeSave](../src/Lifecycle.cs#L125-L144)先处理同帧孵化但还没等到下一次扫描的角色，拒绝重复的成员编号。[MemberSchema](../src/MemberSchema.cs)处理持久记录，[Biology](../src/Biology.cs#L49-L120)在航程结算后确认成长，等下次创建时换骨架。仍被牵引的成员只在[原版出生点读取处](../src/Spawn.cs#L14-L46)尝试复用持绳者的合法位置，绑定有歧义时使用原位置。
- 人类船医仍使用自己的救援 AI。[AllowRescue](../src/Combat/Health.cs#L31-L41)只在救援目标判断中放行受管且正式入队的宠物，其余筛选继续执行。B11 记录一次原版自主治疗，活力从 −4 到 0。这个样本只能说明该次施药确实发生。
- 自主进食需要[随尸体保存的证据](../src/Combat/State.cs#L43-L107)。死亡前检查生前敌对关系，确认死亡后再写入。复活时清除旧证据。P5 将三具同种但关系不同的尸体分别读回，只有生前确认敌对的一具通过检查。未知来源默认拒绝。玩家直接抓握和进食保留独立输入。
- 人类档案还会影响绘图。1.2.5 的[上颚案例](creature-crew.zh-CN.md)说明为什么需要在 `Limb.Draw` 经过的人脸取图逻辑处检查物种和职业。头像的[头部、下颚和头甲](../src/Equip/WildSkin.cs#L38-L66)分别绘制。

## 直接操控时的夜视

`InstallSenses` 为 `LightManager.RenderLightMap` 安装前缀、后缀和最终器。只有光照启用且本机直接控制的是已登记迅猛龙时，`BeginNightVision` 才会记录全局与各舱室环境光，并把每个 RGB 通道抬至 89/255（约 34.9%）。这是环境光下限，不是发光物品，也不是热感距离设置。

后缀在光照贴图完成后采样热感图，并从采样值中扣除这次临时增加的环境光差值。Harmony 最终器负责恢复原有全局与舱室颜色，即使渲染抛出异常也会执行；插件卸载时还会清除残留状态。热感阈值、墙体遮挡和水下屏幕边缘声源显示均未改动。装备验证器只证明钩子注册与状态清理，不代替实机画面验收。

## 如何复核或适配另一种生物

先运行[离线检查](../tools/verify.ps1)，核对同版本插件的补丁安装与卸载、内容合并、头像和本地化。再用战役副本重现[实机对照](observations.md)。给新物种记录原生控制器、可达区域、身体轴、关节、进食证据、医疗入口和装备挂点。对水生或大型生物，先验证它在自然环境中的护卫与召回，再决定可用的舱内动作。计划中的每个物种还需要自己的入队途径和专属物品。
