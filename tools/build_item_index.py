"""Build searchable 12.4.1 item data from the target client's static assets."""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
import gzip
import hashlib
import json
from pathlib import Path
import re
import sys


REWARD_NAMES = {
    0: "NONE", 1: "FRIENDSHIP_POINT", 2: "ENERGY", 3: "GOLD",
    4: "CASH", 5: "TROPHY", 6: "CHAOTIC_STONE", 13: "SELECT_SWORD",
    14: "PAY_CASH", 28: "BURNING", 61: "FARMING_TOKEN", 99: "PAY_CASH",
    100: "ITEM", 103: "PACKAGE", 200: "HERO", 220: "HERO_SENTIENCE",
    300: "GACHA", 301: "CHAOTIC_GACHA", 307: "SELECT_HERO_ITEM",
    500: "TERM_BOOSTER", 502: "UNKNOWN_502", 700: "COSTUME",
    800: "DIMENSION_SHIFTING", 801: "EMBLEM_REWARD_SLOT",
}
RANDOM_OR_SELECT_REWARDS = frozenset({13, 300, 301, 307, 801})
ACTIVE_TYPES = frozenset((*range(300, 353), 365, 400, 401, 402, 403, 800, 801))
LIMITED_ITEM_TYPES = frozenset({110, 111, 112, 113, 121})
LIMITED_ITEM_IDS = frozenset({115, 116, 135, 234, 1_320_001, 1_320_002, 1_320_003, 1_320_004})
UNLIMITED_MAX_STACK_SENTINEL = 999


def _keyed_rows(tree: dict, id_field: str) -> dict[int, dict]:
    keys = tree.get("keys")
    values = tree.get("values")
    if not isinstance(keys, list) or not isinstance(values, list) or len(keys) != len(values):
        raise ValueError(f"invalid {tree.get('m_Name')} cache")
    result: dict[int, dict] = {}
    for key, row in zip(keys, values, strict=True):
        row_id = int(row[id_field])
        if int(key) != row_id or row_id in result:
            raise ValueError(f"invalid row in {tree.get('m_Name')}")
        result[row_id] = row
    return result


def _load_current_tables(
    bundle: Path, unitypy_root: Path,
) -> tuple[dict[int, dict], dict[int, dict]]:
    sys.path.insert(0, str(unitypy_root))
    import UnityPy  # type: ignore

    matches: dict[str, dict] = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name != "MonoBehaviour":
            continue
        try:
            tree = obj.read_typetree()
        except Exception:
            continue
        name = tree.get("m_Name")
        if name in {"ITEM", "ITEM_PACKAGE"}:
            if name in matches:
                raise ValueError(f"duplicate {name} object")
            matches[name] = tree
    if set(matches) != {"ITEM", "ITEM_PACKAGE"}:
        raise ValueError("current ITEM or ITEM_PACKAGE object is missing")
    return _keyed_rows(matches["ITEM"], "itemID"), _keyed_rows(
        matches["ITEM_PACKAGE"], "id"
    )


def _enum_aliases(dump_path: Path) -> dict[int, list[str]]:
    text = dump_path.read_text(encoding="utf-8", errors="strict")
    match = re.search(r"public enum ITEM_TYPE\b(?P<body>.*?)\n}\n", text, re.DOTALL)
    if match is None:
        raise ValueError("ITEM_TYPE enum is missing")
    aliases: dict[int, list[str]] = defaultdict(list)
    for name, raw_value in re.findall(
        r"public const ITEM_TYPE\s+([A-Za-z0-9_]+)\s*=\s*(-?[0-9]+);",
        match.group("body"),
    ):
        aliases[int(raw_value)].append(name)
    return dict(aliases)


def _preferred_alias(aliases: list[str]) -> str:
    preferred = [
        name for name in aliases
        if name not in {"None"} and not name.endswith(("Start", "End"))
    ]
    return (preferred or aliases or [""])[0]


def _category(item_type: int) -> str:
    if 1 <= item_type <= 17:
        return "装备与实例"
    if 100 <= item_type <= 141:
        return "材料与卡片"
    if 200 <= item_type <= 208:
        return "ISO-8"
    if 300 <= item_type <= 365:
        return "主动道具"
    if 400 <= item_type <= 404:
        return "礼包与英雄"
    if 500 <= item_type <= 602:
        return "实例、货币与活动物品"
    if item_type == 700:
        return "制服"
    if 800 <= item_type <= 801:
        return "主题"
    if item_type >= 100_000_000:
        return "客户端虚拟物品"
    return "其他"


def _implementation_status(item_type: int) -> str:
    if item_type == 600:
        return "账户经济资源；由 ugi 等权威字段读写，不走背包 UseItem"
    if item_type == 601:
        return "背包活动代币；由对应玩法或商店事务消费"
    if item_type == 404:
        return "英雄领域对象；必须复用英雄获得、重复转化与账号事务"
    if item_type == 700:
        return "制服领域对象；必须复用制服拥有状态与账号事务"
    if item_type == 14:
        return "徽章专域；权威拥有状态不在普通 inventory"
    if item_type in {15, 16, 140, 141}:
        return "团队增益专域；权威状态不在普通 inventory"
    if item_type == 302:
        return "已完成：通用 UseItem 英雄经验药"
    if item_type == 307:
        return "部分完成：商城直选已完成；邮件选择器与背包入口待接线"
    if item_type in {303, 317, 318, 334, 335}:
        return "已有确定性规划器；生产入口仍关闭"
    if item_type in {310, 315, 323, 326, 327}:
        return "已有英雄券规划器；生产入口仍关闭"
    if item_type == 321:
        return "资格规则未闭合；关闭"
    if item_type in {306, 350, 351, 800, 801}:
        return "确定性规则已知；仍需协议、回包与事务接线"
    if item_type in {301, 304, 312, 316, 319, 324, 340, 341, 346, 352}:
        return "专用系统道具；需复用对应领域事务"
    if item_type in {300, 347, 348, 349, 365}:
        return "随机或动态规则未闭合；关闭"
    if item_type in {305, 313}:
        return "客户端标记未使用；当前 ITEM 无记录"
    if 308 <= item_type <= 345:
        return "需闭合目标资格、领域变更与成功回包"
    if 400 <= item_type <= 403:
        return "礼包容器；待统一奖励服务与 UseItem 事务接线"
    if item_type == 106:
        return "漫画卡领域已完成；实例必须由专用 materializer 处理"
    if item_type in ACTIVE_TYPES:
        return "尚未接入生产使用入口"
    return "被动对象或材料；由对应功能消费，不走通用 UseItem"


def _admin_grant_mode(item_type: int, max_stack: int) -> tuple[str, bool]:
    if item_type == 600:
        return "账户余额；通过余额管理入口处理", False
    if item_type in {14, 15, 16, 140, 141, 307, 404, 500, 501, 700} or item_type >= 100_000_000:
        return "领域对象或虚拟物品；不直接写入普通背包", False
    if max_stack == 1:
        return "非堆叠实例；需所属领域实例构造", False
    return "普通堆叠物品；可复用背包账本发放", True


def _storage_semantics(item_type: int) -> str:
    if item_type in {1, 2, 3, 4, 7, 8, 11}:
        return "背包非堆叠实例；每个对象有独立 ISN 与实例状态"
    if item_type in {9, 10, 12}:
        return "背包堆叠材料"
    if item_type == 14:
        return "徽章专域；永久拥有状态在 userEmblemInfo.emblemList"
    if item_type in {15, 16, 140, 141}:
        return "团队增益专域；权威状态在 userTeamBuffInfo"
    if item_type == 600:
        return "账号余额/货币伪物品；不按 inventory 栈解释"
    if item_type == 601:
        return "背包堆叠活动代币；仅客户端指定 ID 启用硬总量上限"
    if item_type == 404:
        return "英雄域对象；不按通用 inventory 栈解释"
    if item_type == 700:
        return "制服域对象；由制服账号状态处理"
    if item_type == 307:
        return "选择器资格物；按既定规则由邮件完成选择，不落普通背包"
    if item_type in {800, 801}:
        return "未激活奖励可作 qty=1 背包激活物；激活后由主题拥有集合处理"
    if item_type in {500, 501}:
        return "服务/任务权益；由专用账号状态处理"
    if item_type >= 100_000_000:
        return "客户端虚拟物品；不是普通背包物品"
    return "物品或实例定义；具体投递入口决定是否进入 inventory"


def _stack_semantics(item_id: int, item_type: int, max_stack: int) -> tuple[str, int | None]:
    if item_type in {14, 15, 16, 140, 141, 307, 404, 500, 501, 600, 700} or item_type >= 100_000_000:
        return "不适用；上限由对应账号领域决定", None
    if max_stack == 1:
        return "非堆叠实例；单实例 qty=1，不代表总持有上限", None
    if (
        max_stack != UNLIMITED_MAX_STACK_SENTINEL
        and (item_type in LIMITED_ITEM_TYPES or item_id in LIMITED_ITEM_IDS)
    ):
        return "客户端硬数量上限", max_stack
    return "不是已证总量上限；999 为无限哨兵，其他原始值仅供查表", None


def _sell_semantics(item_type: int, sell_price: int) -> tuple[str, int | None]:
    if item_type in {14, 15, 16, 140, 141, 404, 500, 501, 600, 700, 800, 801} or item_type >= 100_000_000:
        return "不适用或无已证背包出售入口；原始 sellPrice 仅保留查表", None
    if item_type == 106 and sell_price > 0:
        return "已证漫画卡出售金币单价；仍须满足实例 CanSell 状态", sell_price
    if sell_price <= 0:
        return "原始值为 0；不可据此认定存在出售入口", None
    return "候选每件金币配置；仅当对象在 inventory 且通过 ItemData/MyItem.CanSell 时适用", None


def _grade_semantics(item_type: int) -> str:
    if item_type == 600:
        return "货币伪物品静态值；不作为玩家余额品质"
    if 1 <= item_type <= 17:
        return "装备/实例品质字段"
    if item_type == 106:
        return "漫画卡星级/品质字段"
    if item_type == 700:
        return "制服品质/等级字段；不是背包堆叠或售价"
    if item_type in {800, 801}:
        return "主题激活物模板值；不据此推导售价"
    return "类型专用原始 grade；具体含义按对应系统解释"


def _use_value_semantics(item_type: int, use_value: int) -> str:
    if use_value == 0:
        return "原始值 0；当前资料不赋予通用含义"
    if item_type == 300:
        return "RANDOM_PICK 池 ID；随机规则未闭合时不可执行"
    if item_type == 307:
        return "RANDOM_PICK 选择池 ID；须由具体入口验证候选与请求"
    if 400 <= item_type <= 403:
        return "ITEM_PACKAGE 礼包 ID"
    if item_type == 106:
        return "漫画卡类型专用关联值；高阶卡可指向基础卡"
    if item_type in {302, 303, 350, 351}:
        return "对应消耗品的类型专用效果值"
    return "类型专用关联值；不能跨类型统一解释"


def _reward_value_semantics(reward_type: int) -> str:
    labels = {
        1: "友情点数量由 qty 表达；value 为类型专用原值",
        2: "能量奖励；value/qty 须按奖励事务解释",
        3: "金币奖励；value/qty 须按奖励事务解释",
        4: "水晶奖励；value/qty 须按奖励事务解释",
        5: "奖杯奖励；value/qty 须按奖励事务解释",
        6: "混沌之石奖励；value/qty 须按奖励事务解释",
        13: "剑类选择奖励参数；不是通用物品 ID",
        28: "燃烧点数奖励参数；不是通用物品 ID",
        61: "派遣代币奖励参数；不是通用物品 ID",
        99: "付费水晶奖励参数；不是通用物品 ID",
        100: "ITEM.itemID",
        103: "ITEM_PACKAGE.id",
        200: "英雄 ID；必须走英雄领域事务",
        220: "英雄潜能/本能领域参数",
        300: "随机池参数；规则未闭合时不可执行",
        301: "混沌随机池参数；规则未闭合时不可执行",
        307: "英雄选择器参数；须验证候选与请求",
        500: "期限增益领域参数",
        502: "未闭合的类型专用参数",
        700: "制服 ID；必须走制服领域事务",
        800: "主题/次元转移领域参数",
        801: "徽章奖励槽/选择参数",
    }
    return labels.get(reward_type, "类型专用原值；不能统一解释为物品 ID 或数量")


def _escape(value: object) -> str:
    return str(value if value is not None else "").replace("|", "\\|").replace("\r", " ").replace("\n", " ")


def _write_markdown_table(path: Path, title: str, rows: list[dict]) -> None:
    lines = [f"# {title}", "", "ITEM字段来自当前12.4.1；名称语义参考版本单独标记。空白名称或说明表示12.4.1中文资源没有精确键，不补猜测值。", "",
             "| 物品 ID | 中文名 | 原始 itemType | 枚举名 | 原始 grade | 原始 maxStackCount | 有效堆叠规则 | 原始 sellPrice | 出售语义 | 原始 useValue | 后端状态（类型级） |",
             "|---:|---|---:|---|---:|---:|---|---:|---|---:|---|"]
    for row in rows:
        lines.append(
            "| {item_id} | {name_zh} | {item_type} | {type_name} | {grade} | {max_stack} | {stack_semantics} | {sell_price} | {sell_semantics} | {use_value} | {backend_status_12_2_reference} |".format(
                **{key: _escape(value) for key, value in row.items()}
            )
        )
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--localization-bundle", type=Path, required=True)
    parser.add_argument("--enum-dump", type=Path, required=True)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--unitypy-root", type=Path, required=True)
    parser.add_argument("--json-output", type=Path, required=True)
    parser.add_argument("--docs-dir", type=Path, required=True)
    args = parser.parse_args()

    sys.path.insert(0, str(args.unitypy_root))
    import UnityPy  # type: ignore
    text_tables: dict[str, dict] = {}
    for obj in UnityPy.load(str(args.bundle)).objects:
        if obj.type.name == "MonoBehaviour":
            tree = obj.read_typetree()
            if tree.get("m_Name") in {"ITEM", "ITEM_PACKAGE", "STRING"}:
                text_tables[tree["m_Name"]] = tree
    localization_tree = None
    for obj in UnityPy.load(str(args.localization_bundle)).objects:
        if obj.type.name == "MonoBehaviour":
            tree = obj.read_typetree()
            if tree.get("m_Name") == "Localization_zh_cn":
                localization_tree = tree
                break
    if set(text_tables) != {"ITEM", "ITEM_PACKAGE", "STRING"} or localization_tree is None:
        raise ValueError("Current 12.4.1 ITEM/ITEM_PACKAGE/STRING or Chinese localization is missing")
    string_table = text_tables["STRING"]["table"]
    string_values = dict(zip(string_table["keys"], string_table["values"], strict=True))
    key_to_id = dict(zip(localization_tree["keyTable"]["keys"],
                         localization_tree["keyTable"]["values"], strict=True))
    id_to_value = dict(zip(localization_tree["valueTable"]["keys"],
                           localization_tree["valueTable"]["values"], strict=True))
    localized = {key: id_to_value.get(value_id, "") for key, value_id in key_to_id.items()}
    aliases = _enum_aliases(args.enum_dump)
    items, packages = _load_current_tables(args.bundle, args.unitypy_root)

    item_rows: list[dict] = []
    type_counts: Counter[int] = Counter()
    exact_item_names = {
        item_id: localized.get(f"ITEM_{item_id}", "") for item_id in items
    }
    for item_id in sorted(items):
        raw = items[item_id]
        item_type = int(raw["itemType"])
        type_counts[item_type] += 1
        type_aliases = aliases.get(item_type, [])
        name_zh = exact_item_names[item_id]
        name_source_key = f"ITEM_{item_id}" if name_zh else ""
        if not name_zh and item_type in {1, 2, 3, 4}:
            # Equipment level/quality variants intentionally have no separate
            # localization row.  Every variant shares its slot's base item
            # (the same ID rounded down to xx00), including icon and display
            # name. Resolve from this version's localization, without a fixed count.
            base_item_id = item_id - item_id % 100
            name_zh = exact_item_names.get(base_item_id, "")
            if name_zh:
                name_source_key = f"ITEM_{base_item_id}（装备变体基名）"
        max_stack = int(raw["maxStackCount"])
        sell_price = int(raw["sellPrice"])
        stack_semantics, effective_quantity_limit = _stack_semantics(
            item_id, item_type, max_stack
        )
        sell_semantics, effective_sell_price = _sell_semantics(item_type, sell_price)
        use_value = int(raw["useValue"])
        item_rows.append({
            "item_id": item_id,
            "name_zh": name_zh,
            "name_source_key": name_source_key,
            "description_zh": localized.get(f"ITEM_DESC_{item_id}", ""),
            "item_type": item_type,
            "type_name": _preferred_alias(type_aliases),
            "type_aliases": ", ".join(type_aliases),
            "category": _category(item_type),
            "grade": int(raw["grade"]),
            "grade_semantics": _grade_semantics(item_type),
            "storage_semantics": _storage_semantics(item_type),
            "max_stack": max_stack,
            "stack_semantics": stack_semantics,
            "effective_quantity_limit": effective_quantity_limit,
            "sell_price": sell_price,
            "sell_semantics": sell_semantics,
            "effective_sell_price": effective_sell_price,
            "use_value": use_value,
            "use_value_semantics": _use_value_semantics(item_type, use_value),
            "option1": int(raw["option1"]),
            "option2": int(raw["option2"]),
            "item_group": int(raw["itemGroup"]),
            "equip_hero": int(raw["equip_hero"]),
            "abilities": json.dumps(raw["abilities"], ensure_ascii=False, separators=(",", ":")),
            "obtain_text_key": string_values.get(raw["obtainText"], ""),
            "obtain_text_zh": localized.get(string_values.get(raw["obtainText"], ""), ""),
            "icon_key": string_values.get(raw["iconNameKey"], ""),
            "large_icon_key": string_values.get(raw["largeIconNameKey"], ""),
            "prefab_key": string_values.get(raw["prefabKey"], ""),
            "delete_time_cn_key": string_values.get(raw["deleteTimeCNKey"], ""),
            "backend_status_12_2_reference": _implementation_status(item_type),
            "admin_grant_mode": _admin_grant_mode(item_type, max_stack)[0],
            "admin_stack_grant_supported": _admin_grant_mode(item_type, max_stack)[1],
        })

    item_lookup = {row["item_id"]: row for row in item_rows}
    package_item_ids: dict[int, list[int]] = defaultdict(list)
    for row in item_rows:
        if 400 <= row["item_type"] <= 403 and row["use_value"] > 0:
            package_item_ids[row["use_value"]].append(row["item_id"])

    package_rows: list[dict] = []
    package_reward_rows: list[dict] = []
    reward_type_counts: Counter[int] = Counter()
    for package_id in sorted(packages):
        rewards = packages[package_id].get("list")
        if not isinstance(rewards, list):
            raise ValueError(f"invalid package {package_id}")
        reward_types = [int(reward["Type"]) for reward in rewards]
        reward_type_counts.update(reward_types)
        linked = package_item_ids.get(package_id, [])
        package_rows.append({
            "package_id": package_id,
            "linked_item_ids": ", ".join(map(str, linked)),
            "linked_item_names_zh": "；".join(item_lookup[item_id]["name_zh"] for item_id in linked),
            "reward_count": len(rewards),
            "reward_types": ", ".join(map(str, sorted(set(reward_types)))),
            "deterministic": not any(value in RANDOM_OR_SELECT_REWARDS for value in reward_types),
            "backend_status_12_2_reference": (
                "含随机或选择奖励，规则闭合前关闭"
                if any(value in RANDOM_OR_SELECT_REWARDS for value in reward_types)
                else "内容确定；仍须由统一奖励事务验证各奖励领域后开放"
            ),
        })
        for reward in sorted(rewards, key=lambda row: int(row["order"])):
            reward_type = int(reward["Type"])
            reward_value = int(reward["value"])
            reward_item = item_lookup.get(reward_value) if reward_type == 100 else None
            package_reward_rows.append({
                "package_id": package_id,
                "order": int(reward["order"]),
                "reward_type": reward_type,
                "reward_type_name": REWARD_NAMES.get(reward_type, f"TYPE_{reward_type}"),
                "value": reward_value,
                "value_semantics": _reward_value_semantics(reward_type),
                "value_name_zh": reward_item["name_zh"] if reward_item else "",
                "quantity": int(reward["qty"]),
                "highlight_count": int(reward["highlightCount"]),
                "jackpot": int(reward["jackpot"]),
                "isn": int(reward["isn"]),
                "vip_level": int(reward["vipLevel"]),
            })

    type_rows = []
    for item_type in sorted(type_counts):
        type_aliases = aliases.get(item_type, [])
        type_rows.append({
            "item_type": item_type,
            "type_name": _preferred_alias(type_aliases),
            "type_aliases": ", ".join(type_aliases),
            "category": _category(item_type),
            "item_count": type_counts[item_type],
            "backend_status_12_2_reference": _implementation_status(item_type),
        })

    bundle_hash = hashlib.sha256(args.bundle.read_bytes()).hexdigest()
    active_rows = [row for row in item_rows if row["item_type"] in ACTIVE_TYPES]
    result = {
        "schema_version": 3,
        "client_version": "12.4.1",
        "source": {
            "item_asset": "ITEM",
            "package_asset": "ITEM_PACKAGE",
            "text_bundle_path": args.bundle.as_posix(),
            "bundle_sha256": bundle_hash,
            "localization_asset": "Localization_zh_cn",
            "localization_bundle_path": args.localization_bundle.as_posix(),
            "localization_bundle_sha256": hashlib.sha256(args.localization_bundle.read_bytes()).hexdigest(),
            "string_asset": "STRING",
            "localization_key_count": len(key_to_id),
            "localization_value_count": len(id_to_value),
            "item_type_enum_source": args.enum_dump.as_posix(),
            "item_type_enum_sha256": hashlib.sha256(args.enum_dump.read_bytes()).hexdigest(),
            "legacy_reference_path": "F:/Codex/openmff/work/item_reference",
            "field_semantics_reference_version": "12.2.0-research; raw static values are 12.4.1",
        },
        "summary": {
            "item_count": len(item_rows),
            "item_type_count": len(type_rows),
            "exact_localized_name_count": sum(bool(value) for value in exact_item_names.values()),
            "localized_name_count": sum(bool(row["name_zh"]) for row in item_rows),
            "localized_description_count": sum(bool(row["description_zh"]) for row in item_rows),
            "active_item_count": len(active_rows),
            "active_localized_name_count": sum(bool(row["name_zh"]) for row in active_rows),
            "package_count": len(package_rows),
            "package_reward_row_count": len(package_reward_rows),
            "deterministic_package_count": sum(row["deterministic"] for row in package_rows),
        },
        "type_rows": type_rows,
        "items": item_rows,
        "active_items": active_rows,
        "packages": package_rows,
        "package_rewards": package_reward_rows,
        "reward_type_counts": [
            {"reward_type": key, "reward_type_name": REWARD_NAMES.get(key, f"TYPE_{key}"), "row_count": value}
            for key, value in sorted(reward_type_counts.items())
        ],
    }
    args.json_output.parent.mkdir(parents=True, exist_ok=True)
    serialized = json.dumps(result, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    if args.json_output.name.endswith(".json.gz"):
        with args.json_output.open("wb") as raw:
            with gzip.GzipFile(filename="", fileobj=raw, mode="wb", compresslevel=9, mtime=0) as compressed:
                compressed.write(serialized)
    else:
        args.json_output.write_bytes(serialized)

    args.docs_dir.mkdir(parents=True, exist_ok=True)
    summary = result["summary"]
    fallback_name_count = summary["localized_name_count"] - summary["exact_localized_name_count"]
    (args.docs_dir / "README.zh-CN.md").write_text(
        "# 12.4.1 物品静态目录\n\n"
        "本目录由当前12.4.1客户端text与简体中文本地化资源重建。静态目录供网页搜索、开发研究和后续模块共用；它不是玩家背包，也不等于运行时玩法配置。\n\n"
        "## 当前资料规模\n\n"
        f"- ITEM：{summary['item_count']:,} 条，{summary['item_type_count']} 个实际类型。\n"
        f"- 中文名称：{summary['localized_name_count']:,} 条全覆盖；其中 {summary['exact_localized_name_count']:,} 条使用自身精确键，{fallback_name_count:,} 条使用当前本地化中的关联基名。\n"
        f"- 精确中文说明：{summary['localized_description_count']:,} 条。\n"
        f"- 主动道具、礼包与主题：{summary['active_item_count']:,} 条，其中中文名称覆盖 {summary['active_localized_name_count']:,} 条。\n"
        f"- ITEM_PACKAGE：{summary['package_count']:,} 个，奖励明细 {summary['package_reward_row_count']:,} 行；静态确定性礼包 {summary['deterministic_package_count']:,} 个。\n\n"
        "## 来源与版本\n\n"
        "- ITEM、ITEM_PACKAGE、STRING：当前12.4.1 `text` bundle；文件SHA-256记在 `item-index.json.gz`。\n"
        "- 名称与说明：当前12.4.1 `localization_zh_cn` bundle；其SHA-256也记在索引中。\n"
        "- 类型枚举：当前12.4.1 IL2CPP `dump.cs`；路径和SHA-256记在索引中。\n"
        "- `F:/Codex/openmff/work/item_reference/` 的Excel/Markdown是12.2.0历史研究输入，只复用字段语义假设和查阅结构；不得用其静态行值覆盖本索引。\n\n"
        "## 使用边界\n\n"
        "- 结构化静态索引为项目根目录下的 `content/12.4.1/item-index.json.gz`；后台和开发工具读取它。\n"
        "- 玩家持久化库存仍以账号数据库中的背包账本为准；该索引不会写入或替代玩家状态。\n"
        "- `可静态解析` 不等于 `生产已开放`。随机概率、隐藏阈值和服务端动态规则未闭合时保持关闭。\n"
        "- `maxStackCount=1` 的对象必须由所属领域提供实例 materializer，不能用空属性通用行代替。\n"
        "- `maxStackCount` 和 `sellPrice` 是 ITEM 原始字段，不对每种类型都有同一语义。资料同时给出有效规则；货币 type 600 的两个字段明确标为不适用。\n"
        "- `grade`、`useValue`、`option1/2`、`itemGroup`、`equip_hero` 和 `abilities` 也都是类型专用原始字段；不能跨类型套用一种解释。\n"
        "- `backend_status_12_2_reference` 仅描述旧12.2实现研究状态，不代表12.4.1当前业务是否完成；业务入口应由各领域配置和测试独立决定。\n\n"
        "## 分卷\n\n"
        "- [物品类型与后端状态](types.zh-CN.md)\n"
        "- [主动道具 300–316](active-300-316.zh-CN.md)\n"
        "- [主动道具 317–335](active-317-335.zh-CN.md)\n"
        "- [主动道具 336–365](active-336-365.zh-CN.md)\n"
        "- [礼包 400–403](active-400-403.zh-CN.md)\n"
        "- [主题 800–801](active-800-801.zh-CN.md)\n"
        "- [礼包与奖励说明](packages.zh-CN.md)\n\n"
        "## 证据\n\n"
        f"- 客户端版本：12.4.1。\n- text bundle SHA-256：`{bundle_hash}`。\n"
        "- 名称只使用当前中文本地化表：普通物品取自身 `ITEM_<ID>`；装备等级/品质变体取同槽位 xx00 基名，并在名称来源键字段标明。\n"
        "- 说明仅使用自身 `ITEM_DESC_<ID>` 精确键；没有精确说明的单元格保持空白。\n"
        "- 重建命令见项目 `docs/item-reference/README.zh-CN.md` 的来源段及 `docs/phase14-gm.md`。\n",
        encoding="utf-8",
    )

    type_lines = ["# 物品类型与后端状态", "", "后端状态列是12.2.0历史实现参考，不代表当前12.4.1完成度。", "", "| 类型 | 枚举名 | 分类 | 数量 | 12.2历史实现参考 |", "|---:|---|---|---:|---|"]
    for row in type_rows:
        type_lines.append(
            f"| {row['item_type']} | {_escape(row['type_name'])} | {_escape(row['category'])} | {row['item_count']:,} | {_escape(row['backend_status_12_2_reference'])} |"
        )
    (args.docs_dir / "types.zh-CN.md").write_text("\n".join(type_lines) + "\n", encoding="utf-8")

    splits = [
        ("active-300-316.zh-CN.md", "主动道具 300–316", 300, 316),
        ("active-317-335.zh-CN.md", "主动道具 317–335", 317, 335),
        ("active-336-365.zh-CN.md", "主动道具 336–365", 336, 365),
        ("active-400-403.zh-CN.md", "礼包 400–403", 400, 403),
        ("active-800-801.zh-CN.md", "主题 800–801", 800, 801),
    ]
    for filename, title, minimum, maximum in splits:
        _write_markdown_table(
            args.docs_dir / filename,
            title,
            [row for row in active_rows if minimum <= row["item_type"] <= maximum],
        )

    package_type_lines = [
        "# 礼包与奖励说明", "",
        "`ITEM_PACKAGE` 只说明静态内容。凡奖励中包含随机、选择、英雄、制服、Sentience 或实例物品，仍须通过对应领域事务验证后才能开放。", "",
        "| 奖励类型 | 名称 | 明细行数 |", "|---:|---|---:|",
    ]
    for row in result["reward_type_counts"]:
        package_type_lines.append(
            f"| {row['reward_type']} | {row['reward_type_name']} | {row['row_count']:,} |"
        )
    package_type_lines.extend([
        "", "## 当前边界", "",
        f"- 共 {summary['package_count']:,} 个礼包，其中 {summary['deterministic_package_count']:,} 个不含静态随机／选择奖励。",
        "- 确定性只代表无需猜概率，不代表其中每种奖励都已有统一领域处理器。",
        "- 礼包消费与全部奖励必须在一个 detached 账号事务里完成；任一奖励失败时，容器、货币、背包、邮件、回执和 ISN 一并回滚。",
    ])
    (args.docs_dir / "packages.zh-CN.md").write_text("\n".join(package_type_lines) + "\n", encoding="utf-8")
    print(json.dumps(result["summary"], ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
