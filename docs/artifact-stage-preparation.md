# 神器模块：阶段准备（历史）

本文保留开工前盘点，当前实现、来源与实机状态见 [Phase29 神器](phase29-artifact.md)。乌鲁／奥丁结果见 [Phase28](phase28-uru.md)。

- 目标 12.4.1 物品索引有 1,099 个 type 8 条目，本地 text 有 `PRIVATE_GEAR`、`PRIVATE_GEAR_ENCHANT`、`PRIVATE_GEAR_OPTION`、`PRIVATE_GEAR_TRANS`、`PRIVATE_GEAR_BREAK`，并有 `UNLOCK_PRIVATE_STAGE`。这是数据盘点，不是已经校验的可运行目录或已接通的入口。神器不是乌鲁堆叠：每个实例有独立 ISN 和属性，穿戴引用、库存和回执必须同事务提交。
- 旧项目的 `artifact_transaction.py`、`artifact_protocol.py`、`test_artifact_store_integration.py` 和客户端审计已覆盖穿脱／替换、强化、属性变更、转换、分解、锁和出售；优先用来定位已证机制和协议差量。费用、概率、资格和产物目录均重新核对 12.4.1。
- 建议同批核对背包与装备位两条成长入口，以及同类替换时等级转移、未知字段保留和重登投影。旧样本不能证明替换两侧有非零强化进度时如何处理；先用已有证据补查，只有无法闭合又影响交付时才提请决定，不擅自清零或转移。
- 集中验收用独立库提供已获得的神器与耗材，不写正式档，也不把夹具记作自然获得。派遣、商店／掉落入口、未核实的概率和其他装备模块不顺带接入。
