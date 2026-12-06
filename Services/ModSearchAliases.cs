using System.Text;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// Modrinth 不支持中文检索，这里把常见中文关键词映射成英文，显著提升中文搜索命中率。
/// 只做关键词级替换，不改动未识别的部分。
/// </summary>
public static class ModSearchAliases
{
    private static readonly (string Cn, string En)[] Map =
    {
        ("光影包", "shaderpack"),
        ("整合包", "modpack"),
        ("小地图", "minimap"),
        ("背包整理", "inventory sorting"),
        ("背包", "inventory"),
        ("物品栏", "inventory hud"),
        ("优化", "optimization performance"),
        ("性能", "performance"),
        ("光影", "shader"),
        ("材质", "resourcepack"),
        ("家具", "furniture"),
        ("装饰", "decoration"),
        ("传送", "teleport"),
        ("科技", "tech"),
        ("工业", "industrial"),
        ("机械", "machinery"),
        ("魔法", "magic"),
        ("农业", "farming"),
        ("农作物", "crops"),
        ("食物", "food"),
        ("武器", "weapon"),
        ("盔甲", "armor"),
        ("装备", "equipment"),
        ("生物", "mob"),
        ("怪物", "monster"),
        ("界面", "hud"),
        ("任务", "quest"),
        ("附魔", "enchantment"),
        ("村民", "villager"),
        ("建筑", "building"),
        ("存档", "backup"),
        ("备份", "backup"),
        ("管道", "pipe"),
        ("存储", "storage"),
        ("箱子", "chest"),
        ("经济", "economy"),
        ("货币", "currency"),
        ("枪械", "gun"),
        ("汽车", "vehicle"),
        ("飞机", "aircraft"),
        ("恐龙", "dinosaur"),
        ("宠物", "pet"),
        ("龙", "dragon"),
        ("砍树", "tree capitator"),
        ("合成", "crafting"),
        ("配方", "recipe"),
        ("钓鱼", "fishing"),
        ("矿石", "ore"),
        ("挖掘", "mining"),
        ("化学", "chemistry"),
        ("核", "nuclear"),
        ("火箭", "rocket"),
        ("太空", "space"),
        ("星系", "galactic"),
        ("月球", "moon"),
        ("地狱", "nether"),
        ("末地", "end"),
        ("村庄", "village"),
        ("地牢", "dungeon"),
        ("洞穴", "cave"),
        ("地形", "terrain"),
        ("生物群系", "biome"),
        ("天气", "weather"),
        ("季节", "season"),
        ("温度", "temperature"),
        ("口渴", "thirst"),
        ("饥饿", "hunger"),
        ("按键", "keybind"),
        ("自动化", "automation"),
        ("能量", "energy"),
        ("电池", "battery"),
        ("发电机", "generator"),
        ("太阳能", "solar"),
        ("风车", "windmill"),
        ("水车", "watermill"),
        ("电梯", "elevator"),
        ("滑翔", "glider"),
        ("飞行", "flight"),
        ("游泳", "swimming"),
        ("骑乘", "riding"),
        ("生命", "health"),
        ("伤害", "damage"),
        ("技能", "skill"),
        ("等级", "leveling"),
        ("经验", "experience")
    };

    /// <summary>把中文关键词替换成英文；没有命中则原样返回。</summary>
    public static string BuildQuery(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return query;

        // 整句精确命中优先
        foreach (var (cn, en) in Map)
        {
            if (string.Equals(query.Trim(), cn, StringComparison.OrdinalIgnoreCase))
                return en;
        }

        var sb = new StringBuilder(query);
        bool hit = false;
        // 维护一个字符串快照，仅在发生替换后重建，避免每次遍历都 ToString 整个串（O(N·L) 开销）
        string current = sb.ToString();
        foreach (var (cn, en) in Map)
        {
            if (current.Contains(cn, StringComparison.OrdinalIgnoreCase))
            {
                sb.Replace(cn, " " + en + " ");
                current = sb.ToString();
                hit = true;
            }
        }
        return hit ? current.Trim() : query;
    }
}
