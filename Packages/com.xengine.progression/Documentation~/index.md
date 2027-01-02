# Progression

独立的成长包只依赖 Runtime 和 GAS。2D 关卡通过 `LevelFlow2D.Hero` 提供同一份成长状态。单独接入时在主线程创建 `Progression`，角色离场时调用 `Dispose()` 解除它授予的技能与效果。

## 配置角色

在 Create → Gameplay → Progression Rules 创建规则资产。Items 按稳定 ID 配置堆叠上限、装备槽位、最低等级和 GAS 效果。Slots 限制不同物品的种类数，每种物品只占一个堆叠。装备保留在背包，已穿戴的最后一件不可出售或消耗。无槽位且具有效果的物品可用 `Consume(id)` 消耗。

- Next Rank 依次填写每次升级所需的经验。一次获得大量经验允许连升，每升一级获得一点技能点，达到末级后保留剩余经验。Rank Bonus 和装备使用独立的 Infinite 效果，Stacking Type 选 None。等级通过 ASC.SetLevel 和效果等级传给 GAS。
- Skills 可以设置最低等级、前置技能、消耗点数和输入编号。技能 ID、物品 ID 在同类中必须唯一，技能资产的 Unique Name 应与已有技能区分。用 `Learn(id)` 学习，用 `Equip(id)`、`Unequip(slot)` 换装。清理角色效果后调用 `Refresh()`。Level Flow 已订阅 Revived。
- 在 Create → Gameplay → Loot Table 创建掉落表。每次抽取按非负权重选择一项，数量在 Min 与 Max 之间，包含两个端点。空物品名表示无掉落。测试可传 seed 复现同一抽取序列。

```csharp
var store = new ProgressStore();
var loaded = await store.LoadAsync(0);
if (loaded.Data is null && loaded.Error is not null)
    throw new System.IO.InvalidDataException(loaded.Error);

// 以下绑定、领取和快照操作在游戏主线程执行。
using var hero = new Progression(loaded.Data ?? new ProgressData(), rules, asc);
var gift = new Reward { Item = "sun", Experience = 100, Gold = 10 };
if (hero.Grant(gift, receipt: "chapter1/first-chest"))
    await store.SaveAsync(0, hero.Data);
```

`Grant` 先验证全部物品、容量、扣费和数量范围，随后一次性更新。非空 receipt 表示同一份存档只能领取一次。空 receipt 用于重复交易。失败不会扣除钥匙和金币。修改业务数据时建议通过这些方法更新，以触发 Changed。直接修改 ProgressData 后需要显式保存。

## 本地文件与版本

- 默认目录为 `Application.PersistentDataPath/Progress`。槽位为 0 到 9，使用独立 JSON 和一份 .bak。可向 ProgressStore 构造函数传入应用自己的根目录。存档上限为 8 MiB，调用 SaveAsync 前在主线程完成数据快照，文件操作切到后台。同一进程内相同槽位按提交顺序执行。退出前等待最后一次写入。
- 写入先冲刷同目录唯一临时文件，再执行替换。损坏的主文件不会挤掉有效备份。主文件解析失败会尝试备份，LoadResult.Backup 表示本次是否恢复，Error 保留主文件错误。两个文件均不存在时 Data 和 Error 都为空。格式高于当前版本时拒绝读写，避免降级覆盖。
- 版本 1 迁移到 2 时沿用旧房间作为复活房间。对象、技能、房间改名需要项目提供 ID 映射。文件记录世界和成长数据，不持久化引擎对象、运行时句柄、弹道和技能中间帧。仅为本机单进程设计，未实现跨进程写锁、云同步或防作弊。

[2D 关卡接入](../../com.xengine.2d.levels/Documentation~/index.md) · [可运行用例](../../com.xengine.2d.levels/Tests~/LevelProbe.cs)
