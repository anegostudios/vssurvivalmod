using System.Globalization;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods.WorldEdit;

#nullable disable

namespace Vintagestory.ServerMods
{
    public static class TreeToolRegisterUtil
    {
        public static void Register(ModSystem mod)
        {
            ((WorldEdit.WorldEdit)mod).RegisterTool("TreeGen", typeof(TreeGenTool));
        }
    }

    internal class TreeGenTool : ToolBase
    {
        private readonly LCGRandom rand;
        private TreeGeneratorsUtil treeGenerators;

        public float MinTreeSize
        {
            get { return workspace.FloatValues["std.treeToolMinTreeSize"]; }
            set { workspace.FloatValues["std.treeToolMinTreeSize"] = value; }
        }

        public float MaxTreeSize
        {
            get { return workspace.FloatValues["std.treeToolMaxTreeSize"]; }
            set { workspace.FloatValues["std.treeToolMaxTreeSize"] = value; }
        }

        public string TreeVariant
        {
            get { return workspace.StringValues["std.treeToolTreeVariant"]; }
            set { workspace.StringValues["std.treeToolTreeVariant"] = value; }
        }

        public int WithForestFloor
        {
            get { return workspace.IntValues["std.treeToolWithForestFloor"]; }
            set { workspace.IntValues["std.treeToolWithForestFloor"] = value; }
        }

        public float VinesGrowthChance
        {
            get { return workspace.FloatValues["std.treeToolVinesGrowthChance"]; }
            set { workspace.FloatValues["std.treeToolVinesGrowthChance"] = value; }
        }

        public TreeGenTool()
        {
        }

        public TreeGenTool(WorldEditWorkspace workspace, IBlockAccessorRevertable blockAccess) : base(workspace, blockAccess)
        {
            rand = new LCGRandom();
            if (!workspace.FloatValues.ContainsKey("std.treeToolMinTreeSize")) MinTreeSize = 0.7f;
            if (!workspace.FloatValues.ContainsKey("std.treeToolMaxTreeSize")) MaxTreeSize = 1.3f;
            if (!workspace.StringValues.ContainsKey("std.treeToolTreeVariant")) TreeVariant = null;

            if (!workspace.FloatValues.ContainsKey("std.treeToolVinesGrowthChance")) VinesGrowthChance = 0;
            if (!workspace.IntValues.ContainsKey("std.treeToolWithForestFloor")) WithForestFloor = 0;
        }

        public override Vec3i Size
        {
            get { return new Vec3i(0, 0, 0); }
        }


        public override bool OnWorldEditCommand(WorldEdit.WorldEdit worldEdit, TextCommandCallingArgs callerArgs)
        {
            var player = (IServerPlayer)callerArgs.Caller.Player;
            var args = callerArgs.RawArgs;
            if (treeGenerators == null)
            {
                treeGenerators = new TreeGeneratorsUtil(worldEdit.sapi);
            }

            string cmd = args.PopWord();
            switch (cmd)
            {
                case "tsizemin":
                    {
                        float size = 0.7f;
                        if (args.Length > 0) float.TryParse(args[0], NumberStyles.Any, GlobalConstants.DefaultCultureInfo, out size);
                        MinTreeSize = size;

                        WorldEdit.WorldEdit.Good(player, "Tree Min Size=" + size + " set.");

                        return true;
                    }

                case "tsizemax":
                    {
                        float size = 0.7f;
                        if (args.Length > 0) float.TryParse(args[0], NumberStyles.Any, GlobalConstants.DefaultCultureInfo, out size);
                        MaxTreeSize = size;

                        WorldEdit.WorldEdit.Good(player, "Tree Max Size=" + size + " set.");

                        return true;
                    }

                case "tsize":
                    {
                        float min = 0.7f;
                        if (args.Length > 0) float.TryParse(args[0], NumberStyles.Any, GlobalConstants.DefaultCultureInfo, out min);
                        MinTreeSize = min;

                        float max = 1.3f;
                        if (args.Length > 1) float.TryParse(args[1], NumberStyles.Any, GlobalConstants.DefaultCultureInfo, out max);
                        MaxTreeSize = max;

                        WorldEdit.WorldEdit.Good(player, "Tree Min Size=" + min + ", max size =" + MaxTreeSize + " set.");

                        return true;
                    }

                case "trnd":
                    return true;

                case "tforestfloor":
                    var on = args.PopBool(false);
                    this.WithForestFloor = on==true ? 1 : 0;
                    WorldEdit.WorldEdit.Good(player, "Forest floor generation now {0}.", on == true ? "on": "off");
                    return true;

                case "tvines":
                    float chance = (float)args.PopFloat(0);
                    this.VinesGrowthChance = chance;
                    WorldEdit.WorldEdit.Good(player, "Vines growth chance now at {0}.", chance);
                    return true;


                case "tv":
                    int index;

                    string variant = args.PopWord();

                    bool numeric = int.TryParse(variant, NumberStyles.Any, GlobalConstants.DefaultCultureInfo, out index);

                    treeGenerators.ReloadTreeGenerators();

                    if (numeric)
                    {
                        var val = treeGenerators.GetGenerator(index);
                        if (val.Key == null)
                        {
                            WorldEdit.WorldEdit.Bad(player, "No such tree variant found.");
                            return true;
                        }

                        TreeVariant = val.Key.ToShortString();
                        WorldEdit.WorldEdit.Good(player, "Tree variant " + val.Key + " set.");

                    } else
                    {
                        if (variant != null && treeGenerators.GetGenerator(new AssetLocation(variant)) != null)
                        {
                            TreeVariant = variant;
                            WorldEdit.WorldEdit.Good(player, "Tree variant " + variant + " set.");
                        } else
                        {
                            WorldEdit.WorldEdit.Bad(player, "No such tree variant found.");
                        }
                    }

                    return true;
            }

            return false;
        }

        public override void OnInteractStart(WorldEdit.WorldEdit worldEdit, BlockSelection blockSelection)
        {
            if (blockSelection == null) return;

            if (treeGenerators == null)
            {
                treeGenerators = new TreeGeneratorsUtil(worldEdit.sapi);
            }

            if (TreeVariant == null)
            {
                var player = (IServerPlayer)worldEdit.sapi.World.PlayerByUid(workspace.PlayerUID);
                WorldEdit.WorldEdit.Bad(player, "Please select a tree variant first.");
                return;
            }

            ba.ReadFromStagedByDefault = true;

            treeGenerators.ReloadTreeGenerators();
            var gen = treeGenerators.GetGenerator(new AssetLocation(TreeVariant));

            var treeParams = new TreeGenParams()
            {
                skipForestFloor = WithForestFloor == 0,
                size = MinTreeSize + (float)rand.NextDouble() * (MaxTreeSize - MinTreeSize),
                vinesGrowthChance = VinesGrowthChance
            };

            rand.SetWorldSeed(rand.NextInt());
            gen.GrowTree(ba, blockSelection.Position, treeParams, rand);

            ba.Commit();
        }
    }
}
