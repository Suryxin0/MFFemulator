# 物品类型与后端状态

后端状态列是12.2.0历史实现参考，不代表当前12.4.1完成度。

| 类型 | 枚举名 | 分类 | 数量 | 12.2历史实现参考 |
|---:|---|---|---:|---|
| 1 | EquipWeapon | 装备与实例 | 8,334 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 2 | EquipHead | 装备与实例 | 8,334 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 3 | EquipUpper | 装备与实例 | 8,334 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 4 | EquipLower | 装备与实例 | 8,334 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 7 | EquipSpecial | 装备与实例 | 291 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 8 | Artifact | 装备与实例 | 1,099 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 9 | UpgradeMaterialEquipSpecial | 装备与实例 | 6 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 10 | Sword_Nomal | 装备与实例 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 11 | Sword_Specil | 装备与实例 | 7 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 12 | Sword_Growth | 装备与实例 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 14 | CharacterEmblem | 装备与实例 | 87 | 徽章专域；权威拥有状态不在普通 inventory |
| 15 | TeamBuffItem | 装备与实例 | 108 | 团队增益专域；权威状态不在普通 inventory |
| 16 | TeamBuffItem_Premium | 装备与实例 | 27 | 团队增益专域；权威状态不在普通 inventory |
| 100 | MaterialHeroMap | 材料与卡片 | 294 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 101 | MaterialArtifact | 材料与卡片 | 52 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 102 | MaterialAwaken | 材料与卡片 | 5 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 103 | MaterialBeyond | 材料与卡片 | 4 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 106 | ComicsCard | 材料与卡片 | 882 | 漫画卡领域已完成；实例必须由专用 materializer 处理 |
| 107 | NewTierEvolutionMaterial | 材料与卡片 | 6 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 108 | Uru | 材料与卡片 | 72 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 109 | UruStone | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 110 | MKraanFragment | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 111 | PhoenixForcePiece | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 112 | MKraanCrystal | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 113 | MaterialTitan | 材料与卡片 | 4 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 114 | MaterialPotential | 材料与卡片 | 3 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 115 | SynastryIntensionMaterial | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 116 | SynastryIntensionCombat | 材料与卡片 | 7 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 117 | SynastryIntensionBlast | 材料与卡片 | 7 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 118 | SynastryIntensionSpeed | 材料与卡片 | 7 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 119 | SynastryIntensionUniversal | 材料与卡片 | 7 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 120 | AgentPrivateMaterial | 材料与卡片 | 6 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 121 | AgentToken | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 122 | UruPremium | 材料与卡片 | 136 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 123 | PotentialAwakeMaterial1 | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 124 | PotentialAwakeMaterial2 | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 125 | StoryPiece | 材料与卡片 | 18 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 126 | SpecialEquipAwakenToken | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 127 | ComicCardAwakenToken | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 128 | CosmicCube | 材料与卡片 | 5 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 129 | ArtifactMaterial | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 130 | UpgradeMaterialComicsCard | 材料与卡片 | 6 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 131 | StoryHiddenStone | 材料与卡片 | 6 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 132 |  | 材料与卡片 | 4 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 133 |  | 材料与卡片 | 3 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 134 |  | 材料与卡片 | 13 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 135 | CharacterEmblemItem | 材料与卡片 | 6 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 136 | CharacterEmblemLevelUpItem | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 137 | UpgradeMaterialArtifact | 材料与卡片 | 3 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 138 | UpgradeMaterialHeroAddOn | 材料与卡片 | 2 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 139 | PremiumUpgradeMaterialComicsCard | 材料与卡片 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 140 | TeamBuffItemData | 材料与卡片 | 108 | 团队增益专域；权威状态不在普通 inventory |
| 141 | TeamBuffItemData_Premium | 材料与卡片 | 27 | 团队增益专域；权威状态不在普通 inventory |
| 200 | Iso8White | ISO-8 | 12 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 201 | Iso8Red | ISO-8 | 12 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 202 | Iso8Blue | ISO-8 | 12 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 203 | Iso8Green | ISO-8 | 12 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 204 | Iso8Orange | ISO-8 | 12 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 205 | Iso8Yellow | ISO-8 | 12 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 206 | Iso8Purple | ISO-8 | 12 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 207 | Iso8Black | ISO-8 | 12 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 300 | ConsumableRandomPick | 主动道具 | 1,677 | 随机或动态规则未闭合；关闭 |
| 301 | ConsumableClearTicket | 主动道具 | 1 | 专用系统道具；需复用对应领域事务 |
| 302 | ConsumableExpPotion | 主动道具 | 6 | 已完成：通用 UseItem 英雄经验药 |
| 303 | ConsumableUniformExpPotion | 主动道具 | 5 | 已有确定性规划器；生产入口仍关闭 |
| 304 | ConsumableISO8UpgradeBoost | 主动道具 | 6 | 专用系统道具；需复用对应领域事务 |
| 306 | ConsumableNicknameChange | 主动道具 | 2 | 确定性规则已知；仍需协议、回包与事务接线 |
| 307 | ConsumableSelectHeroItem | 主动道具 | 554 | 部分完成：商城直选已完成；邮件选择器与背包入口待接线 |
| 308 | ConsumableEvoluteHero | 主动道具 | 5 | 需闭合目标资格、领域变更与成功回包 |
| 309 | ConsumableAwakeHero | 主动道具 | 6 | 需闭合目标资格、领域变更与成功回包 |
| 310 | ConsumableLuxuryEvoluteHero | 主动道具 | 4 | 已有英雄券规划器；生产入口仍关闭 |
| 311 | ConsumableLuxuryAwakeHero | 主动道具 | 5 | 需闭合目标资格、领域变更与成功回包 |
| 312 | ConsumableEquipSpecialBoost | 主动道具 | 6 | 专用系统道具；需复用对应领域事务 |
| 314 | ConsumableTierEvoluteHero | 主动道具 | 1 | 需闭合目标资格、领域变更与成功回包 |
| 315 | ConsumableLuxuryTierEvoluteHero | 主动道具 | 1 | 已有英雄券规划器；生产入口仍关闭 |
| 316 | ConsumableHiddenTicket | 主动道具 | 1 | 专用系统道具；需复用对应领域事务 |
| 317 | ConsumableEvoluteUniform | 主动道具 | 5 | 已有确定性规划器；生产入口仍关闭 |
| 318 | ConsumableLuxuryEvoluteUniform | 主动道具 | 4 | 已有确定性规划器；生产入口仍关闭 |
| 319 | ConsumableISO8UpgradeBoostStack | 主动道具 | 6 | 专用系统道具；需复用对应领域事务 |
| 320 | ConsumableSynastryGradeHero | 主动道具 | 6 | 需闭合目标资格、领域变更与成功回包 |
| 321 | ConsumableLuxurySynastryGradeHero | 主动道具 | 5 | 资格规则未闭合；关闭 |
| 322 | ConsumablePotentialUpgradeHero | 主动道具 | 5 | 需闭合目标资格、领域变更与成功回包 |
| 323 | ConsumableLuxuryPotentialUpgradeHero | 主动道具 | 4 | 已有英雄券规划器；生产入口仍关闭 |
| 324 | ConsumableSpecical | 主动道具 | 247 | 专用系统道具；需复用对应领域事务 |
| 325 | ConsumablePotentialOpenHero | 主动道具 | 1 | 需闭合目标资格、领域变更与成功回包 |
| 326 | ConsumableLuxuryPotentialOpenHero | 主动道具 | 1 | 已有英雄券规划器；生产入口仍关闭 |
| 327 | ConsumableTier3Evolution | 主动道具 | 1 | 已有英雄券规划器；生产入口仍关闭 |
| 328 | ConsumableLuxuryTier3Evolution | 主动道具 | 1 | 需闭合目标资格、领域变更与成功回包 |
| 329 | ConsumablePotential2ndOpenHero | 主动道具 | 1 | 需闭合目标资格、领域变更与成功回包 |
| 330 | ConsumableLuxuryPotentialAwaken2ND | 主动道具 | 1 | 需闭合目标资格、领域变更与成功回包 |
| 331 | ConsumableLuxuryPotential2ndOpenHero | 主动道具 | 1 | 需闭合目标资格、领域变更与成功回包 |
| 332 | ConsumablePotentialUpgradeHero2nd | 主动道具 | 5 | 需闭合目标资格、领域变更与成功回包 |
| 333 | ConsumableLuxuryPotentialUpgradeHero2nd | 主动道具 | 4 | 需闭合目标资格、领域变更与成功回包 |
| 334 | ConsumablePremiumEvoluteUniform | 主动道具 | 5 | 已有确定性规划器；生产入口仍关闭 |
| 335 | ConsumablePremiumLuxuryEvoluteUniform | 主动道具 | 4 | 已有确定性规划器；生产入口仍关闭 |
| 336 | ConsumablePremiumSynastryGradeHero | 主动道具 | 6 | 需闭合目标资格、领域变更与成功回包 |
| 337 | ConsumablePremiumLuxurySynastryGradeHero | 主动道具 | 5 | 需闭合目标资格、领域变更与成功回包 |
| 338 | ConsumablePremiumTier3Evolution | 主动道具 | 1 | 需闭合目标资格、领域变更与成功回包 |
| 339 | ConsumablePremiumLuxuryTier3Evolution | 主动道具 | 1 | 需闭合目标资格、领域变更与成功回包 |
| 340 | ISO8Choice | 主动道具 | 1 | 专用系统道具；需复用对应领域事务 |
| 341 | ConsumableUruAmplify | 主动道具 | 1 | 专用系统道具；需复用对应领域事务 |
| 342 | ConsumableTier4Evolution | 主动道具 | 1 | 需闭合目标资格、领域变更与成功回包 |
| 343 | ConsumableLuxuryTier4Evolution | 主动道具 | 1 | 需闭合目标资格、领域变更与成功回包 |
| 344 | ConsumablePremiumTier4Evolution | 主动道具 | 1 | 需闭合目标资格、领域变更与成功回包 |
| 345 | ConsumablePremiumLuxuryTier4Evolution | 主动道具 | 1 | 需闭合目标资格、领域变更与成功回包 |
| 346 | ComicsCardReawakenTicket | 主动道具 | 6 | 专用系统道具；需复用对应领域事务 |
| 347 | ConsumableCTPConvert | 主动道具 | 1 | 随机或动态规则未闭合；关闭 |
| 348 | ConsumableMightyCTPConvert | 主动道具 | 1 | 随机或动态规则未闭合；关闭 |
| 349 | ConsumableBrilliantCTPConvert | 主动道具 | 1 | 随机或动态规则未闭合；关闭 |
| 350 | ConsumableEnergyGain | 主动道具 | 1 | 确定性规则已知；仍需协议、回包与事务接线 |
| 351 | ConsumableBurningPointGain | 主动道具 | 1 | 确定性规则已知；仍需协议、回包与事务接线 |
| 352 | TeamBuffItemDataPiece | 主动道具 | 2 | 专用系统道具；需复用对应领域事务 |
| 353 | ConsumableExpMaterial3rd | 主动道具 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 360 | ConsumablePotential3rdOpenHero | 主动道具 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 361 | ConsumableLuxuryPotential3rdOpenHero | 主动道具 | 1 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 362 | ConsumablePotentialUpgradeHero3rd | 主动道具 | 5 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 363 | ConsumableLuxuryPotentialUpgradeHero3rd | 主动道具 | 4 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 400 | Package | 礼包与英雄 | 3,103 | 礼包容器；待统一奖励服务与 UseItem 事务接线 |
| 401 | PackageHero | 礼包与英雄 | 240 | 礼包容器；待统一奖励服务与 UseItem 事务接线 |
| 402 | PackageCostume | 礼包与英雄 | 2 | 礼包容器；待统一奖励服务与 UseItem 事务接线 |
| 403 | PackageSentience | 礼包与英雄 | 3 | 礼包容器；待统一奖励服务与 UseItem 事务接线 |
| 404 | Hero | 礼包与英雄 | 751 | 英雄领域对象；必须复用英雄获得、重复转化与账号事务 |
| 500 | Instance | 实例、货币与活动物品 | 76 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 501 |  | 实例、货币与活动物品 | 34 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 503 |  | 实例、货币与活动物品 | 35 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 600 | Money | 实例、货币与活动物品 | 8 | 账户经济资源；由 ugi 等权威字段读写，不走背包 UseItem |
| 601 | EventStageTicket | 实例、货币与活动物品 | 450 | 背包活动代币；由对应玩法或商店事务消费 |
| 602 | EventNonStick | 实例、货币与活动物品 | 9 | 被动对象或材料；由对应功能消费，不走通用 UseItem |
| 700 | Uniform | 制服 | 3,624 | 制服领域对象；必须复用制服拥有状态与账号事务 |
| 800 | PowerSavingTheme | 主题 | 10 | 确定性规则已知；仍需协议、回包与事务接线 |
| 801 | LobbyTheme | 主题 | 6 | 确定性规则已知；仍需协议、回包与事务接线 |
