import copy
import unittest

from tools.review_reward_override import review


class RewardOverrideReview(unittest.TestCase):
    def test_renumber_ambiguity_and_changed_effect_are_never_applied(self):
        version = {"clientVersion": "v1", "bundleSha256": "old"}
        config = dict(version, poolId=13515, candidates=[{"itemId": i, "weight": 500000} for i in (1, 2)])
        old = dict(version, entries=[
            dict(itemId=i, itemType=8, nameZh=str(i), grade=3, useValue=i, maxStack=1, route="Instance")
            for i in (1, 2)], pool={"baseline": [dict(value=i, weight=500000) for i in (1, 2)]})
        new = copy.deepcopy(old)
        new["clientVersion"] = "v2"
        new["entries"][1]["useValue"] += 1
        former = new["entries"].pop(0)
        new["pool"]["baseline"].pop(0)
        for i in (3, 4):
            new["entries"].append(dict(former, itemId=i))
            new["pool"]["baseline"].append(dict(value=i, weight=250000))
        result = review(config, old, new)
        self.assertEqual(result["versionReview"], ["clientVersion"])
        self.assertEqual(result["removed"], [1])
        self.assertEqual(result["candidates"][0]["possibleNewIds"], [3, 4])
        self.assertEqual(result["candidates"][1]["changedFields"], ["useValue"])
        self.assertEqual(config["candidates"][0]["itemId"], 1)
        self.assertEqual(review(config, old, old)["candidates"][0]["status"], "unchanged")
