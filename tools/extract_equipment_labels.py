"""Build the equipment workbench labels from the target game's Chinese and text assets."""

import argparse
from collections import defaultdict
import gzip
import hashlib
import json
from pathlib import Path
import re

import UnityPy


def clean(value):
    return re.sub(r"\[(?:/?url[^\]]*|[0-9a-fA-F]{6,8}|-)\]", "", value).strip()


def keyed(table):
    return dict(zip(table["keys"], table["values"], strict=True))


def read_tables(path, names):
    return {obj.peek_name(): obj.read_typetree() for obj in UnityPy.load(str(path)).objects
            if obj.type.name == "MonoBehaviour" and obj.peek_name() in names}


def build(text, locale, content, output):
    text_tables = read_tables(text, {"ABILITY_LIST", "HERO_SKILL", "ACTION_ABILITY", "CHANGE_SKILL_LOCAL", "ITEM"})
    locale_table = next(obj.read_typetree() for obj in UnityPy.load(str(locale)).objects
                        if obj.type.name == "MonoBehaviour" and "keyTable" in obj.read_typetree())
    values = keyed(locale_table["valueTable"])
    local = {key: values[index] for key, index in keyed(locale_table["keyTable"]).items() if index in values}

    def read(name):
        raw = (content / name).read_bytes()
        return json.loads(gzip.decompress(raw) if name.endswith(".gz") else raw)

    card = read("comic-card-content.json.gz")
    gear = read("special-equipment-content.json")
    artifact = read("artifact-content.json")
    sword = read("sword-content.json")
    jarvis = read("jarvis-content.json.gz")
    uru = read("uru-content.json")
    iso = read("iso8-content.json")
    chosen_skills = {row[1] for rows in card["options"].values() for row in rows if row[1]}
    chosen_skills.update(row["skill"] for rows in gear["options"].values() for row in rows if row["skill"])
    chosen_skills.update(row["innateSkill"] for row in gear["items"].values() if row["innateSkill"])
    chosen_skills.update(row["skillId"] for rows in jarvis["options"].values() for row in rows)
    for data in (artifact["optionGroups"], sword["options"]):
        chosen_skills.update(row["skillId"] for rows in data.values() for row in rows if row["skillId"])

    ability_rows = keyed(text_tables["ABILITY_LIST"])
    abilities = {int(key[8:]): {"name": clean(value), "percent": ability_rows[int(key[8:])]["paramType"][0] == 2}
                 for key, value in local.items() if re.fullmatch(r"ABILITY_\d+", key) and
                 int(key[8:]) in ability_rows and clean(value)}
    hero_skills = keyed(text_tables["HERO_SKILL"])
    groups = {group for ident in chosen_skills if ident in hero_skills for group in hero_skills[ident]["abilityGroupId"]}
    effects = defaultdict(list)
    for effect in text_tables["ACTION_ABILITY"]["values"]:
        if effect["groupId"] in groups:
            effects[effect["groupId"]].append(effect)
    overrides = defaultdict(list)
    for entry in text_tables["CHANGE_SKILL_LOCAL"]["list"]:
        if entry["skillId"] in chosen_skills and entry["localValue"] in local:
            overrides[entry["skillId"]].append(clean(local[entry["localValue"]]))
    skill_names = {}
    for ident in sorted(chosen_skills):
        skill = hero_skills.get(ident)
        parts = list(overrides[ident])
        if skill:
            for group in skill["abilityGroupId"]:
                for effect in effects[group]:
                    ability = effect["abilityId"]
                    if ability not in abilities or ability == 4009:
                        continue
                    label = abilities[ability]["name"]
                    params = []
                    category = None
                    if ability in (321, 322):
                        category = (0, "HERO_SUBTYPE")
                    elif ability in (4029, 4030):
                        category = (2, "SPECIAL_TYPE")
                    elif ability in (426, 427):
                        category = (2, "HERO_SUBTYPE")
                    for index, param_type in enumerate(ability_rows[ability]["paramType"]):
                        value = effect[f"_param{index}"]["value"]
                        if category and category[0] == index:
                            name = local.get(f"{category[1]}_{int(value)}")
                            if name:
                                label = f"{name} · {label}"
                        elif param_type == 2 and value:
                            params.append(f"{value * 100:.3f}".rstrip("0").rstrip(".") + "%")
                        elif param_type == 1 and value and abs(value) < 10000:
                            params.append(f"{value:g}")
                    duration = effect["time"]
                    if duration > 0:
                        params.append(f"{duration:.2f}".rstrip("0").rstrip(".") + "秒")
                    if params:
                        label += " " + " / ".join(params)
                    parts.append(label)
            chance = round(skill["autoAblityRate"] * 100, 3)
            trigger = local.get(f"AUTO_ABILITY_DESC_{skill['autoAbilityId']}")
            if skill["autoAbilityId"] in (2, 3, 31, 32, 41) and trigger:
                threshold = skill["autoAbilityParam"]["v1"] / 100
                parts.append(clean(trigger).replace("{0}", f"{threshold:g}%").replace("%%", "%")
                             .replace("{1}", f"{chance:g}"))
            elif trigger and "{0}" in trigger and "{1}" not in trigger:
                parts.append(clean(trigger).replace("{0}", f"{chance:g}"))
            if skill["cooltime"]:
                parts.append(f"冷却时间 {skill['cooltime']}秒")
        if not parts:
            name = local.get(f"SKILL_{ident}") or local.get(f"ITEM_{ident}")
            if name:
                parts.append(clean(name))
        if parts:
            skill_names[ident] = "；".join(dict.fromkeys(parts))

    items = keyed(text_tables["ITEM"])
    fixed_stats = {}
    for ident in map(int, uru["items"]):
        # The item's first stat value is its ordinary value. The same ability can
        # occur twice because the amplified slot has a different value.
        active = items[ident]["abilities"]
        stats = []
        for row in active[:1] if items[ident]["itemType"] == 108 else active:
            ability, value = row["id"], row["param"]
            if ability not in abilities or not value:
                continue
            label = abilities[ability]
            amount = f"{value * 100:g}%" if label["percent"] else f"{value:g}"
            stats.append(f"{label['name']} {amount}")
        if stats:
            fixed_stats[ident] = "；".join(stats)

    payload = {
        "textSha256": hashlib.sha256(text.read_bytes()).hexdigest(),
        "localizationSha256": hashlib.sha256(locale.read_bytes()).hexdigest(),
        "abilities": abilities,
        "skills": skill_names,
        "isoSets": {int(ident): clean(local[f"ISO_SET_NAME_{ident}"]) for ident in iso["sets"]},
        "swordElements": {i: clean(local[f"SWORD_ELEMENT_{i}"]) for i in range(1, 7)},
        "cardColors": {i: clean(local[f"CARD_AWAKEN_COLOR_{i}"]) for i in range(1, 4)},
        "fixedStats": fixed_stats,
    }
    output.write_text(json.dumps(payload, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n",
                      encoding="utf-8")
    print(f"Localized {len(abilities)} stats, {len(skill_names)}/{len(chosen_skills)} effects and {len(payload['isoSets'])} ISO-8 sets")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for flag in ("text", "locale", "content", "output"):
        parser.add_argument(f"--{flag}", type=Path, required=True)
    build(**vars(parser.parse_args()))
