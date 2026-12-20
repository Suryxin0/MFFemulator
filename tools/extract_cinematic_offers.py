"""Join the active Legendary Battle deluxe registrations to their catalog definitions."""


def cinematic_offers(registration, shop_goods, item_package, action_ability):
    """Build deluxe rows from Login2 cbGoodsList and active 12.4.1 source tables.

    shop_goods maps decimal goods IDs (JSON strings or integers) to public
    ShopCatalog rows. ITEM_PACKAGE and ACTION_ABILITY are Unity type trees.
    """
    packages = {row["id"]: row["list"] for row in item_package["values"]}
    ability_groups = {}
    for row in action_ability["values"]:
        ability_groups.setdefault(row["groupId"], set()).add(row["abilityId"])

    offers = []
    themes = set()
    goods_ids = set()
    for entry in registration:
        theme = entry["cbti"]
        goods_id = entry["goodsID"]
        row = shop_goods.get(str(goods_id), shop_goods.get(goods_id))
        if row is None or row["id"] != goods_id or row["pT"] != 1 or row["price"] <= 0:
            raise ValueError(f"Legendary Battle deluxe goods {goods_id} has no standard crystal sale.")
        if theme in themes or goods_id in goods_ids:
            raise ValueError(f"Duplicate Legendary Battle deluxe registration {theme}/{goods_id}.")
        themes.add(theme)
        goods_ids.add(goods_id)

        primary = {"type": row["gT"], "value": row["gV"], "quantity": row["gQ"]}
        if primary["type"] == 500 and primary["quantity"] == 1:
            contents = [primary.copy()]
        elif primary["type"] == 100 and primary["quantity"] == 1 and primary["value"] in packages:
            contents = [{"type": item["Type"], "value": item["value"], "quantity": item["qty"]}
                        for item in packages[primary["value"]]]
        else:
            raise ValueError(f"Unknown Legendary Battle deluxe item {goods_id}.")

        grants = [reward for reward in contents if reward["type"] == 500]
        if len(grants) != 1 or grants[0]["quantity"] != 1:
            raise ValueError(f"Legendary Battle deluxe goods {goods_id} needs exactly one term unlock.")
        ability_ids = ability_groups.get(grants[0]["value"], set())
        if len(ability_ids) != 1 or min(ability_ids) <= 0:
            raise ValueError(f"Legendary Battle deluxe goods {goods_id} has an ambiguous term unlock.")
        offers.append({"themeId": theme, "goodsId": goods_id, "abilityId": next(iter(ability_ids)),
                       "clientRow": row.copy(), "primary": primary, "contents": contents})
    return sorted(offers, key=lambda row: row["themeId"])
