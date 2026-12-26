using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Frosty.Core.Mod;
using FrostySdk;
using FrostySdk.Ebx;
using FrostySdk.IO;
using FrostySdk.Managers;

namespace Bf1ModBuilder
{
    internal static class Program
    {
        private static string frostyDir = @"E:\Games\BF1-Tools\FrostyModManager";
        private static readonly HashSet<string> resolving = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static Assembly ResolveAssembly(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            if (resolving.Contains(name))
                return null;
            resolving.Add(name);
            try
            {
                if (name.Equals("EbxClasses", StringComparison.OrdinalIgnoreCase))
                    return Assembly.LoadFrom(Path.Combine(frostyDir, "Profiles", "BF1SDK.dll"));

                string dll = name + ".dll";
                foreach (string sub in new[] { "", "ThirdParty", "Profiles", "Plugins" })
                {
                    string candidate = Path.Combine(frostyDir, sub, dll);
                    if (File.Exists(candidate))
                        return Assembly.LoadFrom(candidate);
                }
                return null;
            }
            finally
            {
                resolving.Remove(name);
            }
        }

        private static int Main(string[] args)
        {
            string gameDir = @"E:\SteamLibrary\steamapps\common\Battlefield 1";
            string outRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", ".."));

            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--frosty") frostyDir = args[++i];
                else if (args[i] == "--game") gameDir = args[++i];
                else if (args[i] == "--out") outRoot = args[++i];
            }

            AppDomain.CurrentDomain.AssemblyResolve += ResolveAssembly;
            try
            {
                BuilderRunner.Execute(frostyDir, gameDir, outRoot);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[ERROR] " + ex);
                return 1;
            }
        }
    }

    internal sealed class ModEntry
    {
        public string AssetName;
        public EbxAsset Asset;
    }

    internal sealed class ExplosiveWeaponSpec
    {
        public string Label;
        public string WeaponAsset;
        public int[] TargetFfdIndices;
        public bool KeepBoltReload;
        public int MagCapacity;
        public int NumMagazines;
        public bool ZeroOverheat;
        public float BlastDamage;
        public float InnerBlastRadius;
        public float BlastRadius;
        public float BlastImpulse;
        public Guid FxFileGuid;
        public Guid FxClassGuid;
    }

    internal static class BuilderRunner
    {
        // All three EffectBlueprints verified in win32/gameplay/weapons/bundling/weaponsbundlecommon (loaded on every MP map)
        private static readonly Guid FxMiniFile  = new Guid("1156281d-c597-4171-90ec-933a10526d2b");
        private static readonly Guid FxMiniClass = new Guid("ae9c447e-5474-4739-abcb-d8b7e430f63f");
        private static readonly Guid FxSmallFile  = new Guid("8e35c919-6815-41c0-827d-097ad803bbea");
        private static readonly Guid FxSmallClass = new Guid("1b2d3652-c5aa-41d7-b72a-208fa2b5c150");
        private static readonly Guid FxAtFile  = new Guid("7a0d0432-2644-44ba-9a3c-b735427179db");
        private static readonly Guid FxAtClass = new Guid("a48c40b7-5e0a-44d5-97f7-cc95cfab90ec");

        public static void Execute(string frostyDir, string gameDir, string outRoot)
        {
            Environment.CurrentDirectory = frostyDir;
            ProfilesLibrary.Initialize(new List<Profile>());
            if (!ProfilesLibrary.Initialize("bf1"))
                throw new InvalidOperationException("无法初始化 BF1 Profile。");
            TypeLibrary.Initialize();

            FileSystem fs = new FileSystem(gameDir);
            foreach (FileSystemSource src in ProfilesLibrary.Sources)
                fs.AddSource(src.Path, src.SubDirs);
            fs.Initialize();

            ResourceManager rm = new ResourceManager(fs);
            rm.Initialize();
            AssetManager am = new AssetManager(fs, rm);
            am.Initialize(false);

            Console.WriteLine("[INFO] FrostySdk 已加载，Head=" + fs.Head);

            string airburstPath = Path.Combine(outRoot, "Airburst-Mortar-V2", "V0.5", "Mod", "BF1-Airburst-Frag-40-Pro.fbmod");
            Directory.CreateDirectory(Path.GetDirectoryName(airburstPath));
            BuildAirburstMortarV2(am, fs.Head, airburstPath);
            VerifyFbmod(airburstPath);

            string arsenalPath = Path.Combine(outRoot, "Explosive-Arsenal", "V0.5", "Mod", "BF1-Explosive-Arsenal-4Class.fbmod");
            Directory.CreateDirectory(Path.GetDirectoryName(arsenalPath));
            BuildExplosiveArsenal(am, fs.Head, arsenalPath);
            VerifyFbmod(arsenalPath);

            Console.WriteLine("\n[SUCCESS] 全部 .fbmod 构建并回读校验通过！");
        }

        private static void BuildAirburstMortarV2(AssetManager am, uint gameHead, string outPath)
        {
            Console.WriteLine("\n=== 构建 Mod 1: BF1-Airburst-Frag-40-Pro.fbmod ===");
            var modified = new List<ModEntry>();

            // 1. mortar_airburst: 40 pure airburst shells, ~210m range (InitialSpeed.z = 75), 10 deg wide spread, 99 ammo + 1s replenish
            {
                string name = "gameplay/gadgets/support/mortar/mortar_airburst";
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(name));
                object ffd = asset.Objects.First(o => o.GetType().Name == "FiringFunctionData");

                object disp = GetProp(ffd, "WeaponDispersion");
                foreach (string dname in new[] { "StandDispersion", "CrouchDispersion", "ProneDispersion" })
                {
                    object sub = GetProp(disp, dname);
                    SetProp(sub, "MinAngle", 10.0f);
                    SetProp(sub, "MaxAngle", 10.0f);
                }

                object shot = GetProp(ffd, "Shot");
                object initSpd = GetProp(shot, "InitialSpeed");
                SetProp(initSpd, "z", 75.0f); // (75 * 1.3)^2 / 45 ≈ 211m range
                SetProp(shot, "NumberOfBulletsPerShell", 40);

                object fireLogic = GetProp(ffd, "FireLogic");
                SetProp(fireLogic, "RateOfFire", 45.0f);
                SetProp(fireLogic, "RateOfFireForBurst", 45.0f);

                object ammo = GetProp(ffd, "Ammo");
                SetProp(ammo, "MagazineCapacity", 99);
                SetProp(ammo, "AutoReplenishMagazine", true);
                SetProp(ammo, "AutoReplenishDelay", 1.0f);

                modified.Add(new ModEntry { AssetName = name, Asset = asset });
                Console.WriteLine("  [+] " + name + ": 40发纯空爆破片, InitialSpeed.z=75 (~211m), 扩散=10°, 备弹=99");
            }

            // 2. mortar_projectile_airburst: longer TimeToLive for 210m arc + bigger frag blast radius + no self damage
            {
                string name = "gameplay/gadgets/support/mortar/mortar_projectile_airburst";
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(name));
                object bullet = asset.Objects.First(o => o.GetType().Name == "BulletEntityData");
                SetProp(bullet, "TimeToLive", 25.0f);

                foreach (object exp in asset.Objects.Where(o => o.GetType().Name == "VeniceExplosionEntityData"))
                {
                    float dmg = Convert.ToSingle(GetProp(exp, "BlastDamage"));
                    if (dmg > 0.0f)
                    {
                        SetProp(exp, "InnerBlastRadius", 8.0f);
                        SetProp(exp, "BlastRadius", 15.0f);
                        SetProp(exp, "BlastDamage", 85.0f);
                        SetProp(exp, "AllowDamageToOwner", false);
                    }
                }

                modified.Add(new ModEntry { AssetName = name, Asset = asset });
                Console.WriteLine("  [+] " + name + ": TimeToLive=25s, Blast=85dmg (Inner=8m / Outer=15m), 防自伤");
            }

            // 3. mortar gadget deploy: 45s -> 1s ultra-fast redeploy cooldown + 99 deploy charges
            {
                string name = "gameplay/gadgets/support/mortar/mortar";
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(name));
                foreach (object ffd in asset.Objects.Where(o => o.GetType().Name == "FiringFunctionData"))
                {
                    object ammo = GetProp(ffd, "Ammo");
                    SetProp(ammo, "NumberOfMagazines", 99);
                    SetProp(ammo, "AutoReplenishDelay", 1.0f);
                    SetProp(ammo, "AutoReplenishMagazine", true);
                    SetProp(ammo, "AutoReplenishWhenInactive", true);
                }
                foreach (object wfd in asset.Objects.Where(o => o.GetType().Name == "WeaponFiringData"))
                {
                    SetProp(wfd, "DeployTime", 0.0f);
                    SetProp(wfd, "ReactivateCooldownTime", 0.0f);
                }

                modified.Add(new ModEntry { AssetName = name, Asset = asset });
                Console.WriteLine("  [+] " + name + ": 部署CD 45s -> 1s, 次数=99, DeployTime=0");
            }

            // 4. persistentammo_mortar: ensure immediate spawn availability
            {
                string name = "gameplay/gadgets/support/mortar/persistentammo_mortar";
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(name));
                foreach (object pa in asset.Objects.Where(o => o.GetType().Name == "PersistentAmmoData"))
                {
                    SetProp(pa, "MagazinesAddedOnSpawn", 1);
                    SetProp(pa, "MinimumMagazinesWhenSpawned", 1);
                }
                modified.Add(new ModEntry { AssetName = name, Asset = asset });
                Console.WriteLine("  [+] " + name + ": 出生即带部署弹药");
            }

            WriteFbmod(
                outPath,
                gameHead,
                "Airburst Mortar 40 Frag Pro (Long Range + Wide Spread + 1s CD)",
                "NieRMHY (based on maniac1um/BF1-MODS)",
                "Gameplay",
                "2.0",
                "Pure 40-round Airburst Frag salvo (no incendiary), ~210m range, 10 deg wide spread, 8m/15m blast radius, 99 rounds, and 1s ultra-fast deploy cooldown.",
                "https://github.com/NieRMHY/BF1-MODS",
                modified);
        }

        private static void BuildExplosiveArsenal(AssetManager am, uint gameHead, string outPath)
        {
            Console.WriteLine("\n=== 构建 Mod 2: BF1-Explosive-Arsenal-4Class.fbmod ===");

            // Build bullet-guid -> asset lookup inside weaponsbundlecommon so each weapon clones its exact vanilla ballistics
            var bulletByGuid = new Dictionary<Guid, EbxAssetEntry>();
            foreach (EbxAssetEntry e in am.EnumerateEbx().Where(x => x.Name.StartsWith("gameplay/weapons/common/bullets/", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    EbxAsset bAsset = am.GetEbx(e);
                    bulletByGuid[bAsset.FileGuid] = e;
                }
                catch { }
            }

            var specs = new[]
            {
                new ExplosiveWeaponSpec
                {
                    Label = "突击兵 · SMG 08/18 (小范围爆炸 + 无限弹匣 + 永不过热)",
                    WeaponAsset = "xpack2/gameplay/weapons/maximsmg/maximsmg",
                    TargetFfdIndices = new[] { 0, 1 },
                    KeepBoltReload = false,
                    MagCapacity = 999,
                    NumMagazines = 99,
                    ZeroOverheat = true,
                    BlastDamage = 45.0f,
                    InnerBlastRadius = 1.2f,
                    BlastRadius = 2.5f,
                    BlastImpulse = 350.0f,
                    FxFileGuid = FxMiniFile,
                    FxClassGuid = FxMiniClass
                },
                new ExplosiveWeaponSpec
                {
                    Label = "医疗兵 · Fedorov Avtomat 费德洛夫 (中范围爆炸 + 无限弹匣)",
                    WeaponAsset = "xpack2/gameplay/weapons/fedorovavtomat/fedorovavtomat",
                    TargetFfdIndices = new[] { 0 },
                    KeepBoltReload = false,
                    MagCapacity = 999,
                    NumMagazines = 99,
                    ZeroOverheat = false,
                    BlastDamage = 65.0f,
                    InnerBlastRadius = 1.8f,
                    BlastRadius = 3.5f,
                    BlastImpulse = 550.0f,
                    FxFileGuid = FxSmallFile,
                    FxClassGuid = FxSmallClass
                },
                new ExplosiveWeaponSpec
                {
                    Label = "支援兵 · M1917 MG 勃朗宁 (小范围压制爆炸 + 无限弹匣 + 永不过热)",
                    WeaponAsset = "xpack3/gameplay/weapons/browningm1917/browningm1917",
                    TargetFfdIndices = new[] { 0 },
                    KeepBoltReload = false,
                    MagCapacity = 999,
                    NumMagazines = 99,
                    ZeroOverheat = true,
                    BlastDamage = 45.0f,
                    InnerBlastRadius = 1.2f,
                    BlastRadius = 2.5f,
                    BlastImpulse = 350.0f,
                    FxFileGuid = FxMiniFile,
                    FxClassGuid = FxMiniClass
                },
                new ExplosiveWeaponSpec
                {
                    Label = "侦察兵 · Martini-Henry 马提尼-亨利 (大范围高伤爆炸 + 保留经典单发拉栓换弹)",
                    WeaponAsset = "gameplay/weapons/singleaction/martinihenry/martinihenry",
                    TargetFfdIndices = new[] { 0 },
                    KeepBoltReload = true,
                    MagCapacity = 1,
                    NumMagazines = 200,
                    ZeroOverheat = false,
                    BlastDamage = 130.0f,
                    InnerBlastRadius = 3.0f,
                    BlastRadius = 6.5f,
                    BlastImpulse = 1200.0f,
                    FxFileGuid = FxAtFile,
                    FxClassGuid = FxAtClass
                }
            };

            var modified = new List<ModEntry>();
            foreach (ExplosiveWeaponSpec spec in specs)
            {
                EbxAssetEntry entry = am.GetEbxEntry(spec.WeaponAsset);
                if (entry == null)
                    throw new InvalidOperationException("找不到武器资产: " + spec.WeaponAsset);

                EbxAsset weaponAsset = am.GetEbx(entry);
                var ffds = weaponAsset.Objects.Where(o => o.GetType().Name == "FiringFunctionData").ToList();

                foreach (int ffdIdx in spec.TargetFfdIndices)
                {
                    if (ffdIdx >= ffds.Count)
                        continue;

                    object ffd = ffds[ffdIdx];
                    object ammo = GetProp(ffd, "Ammo");
                    if (spec.KeepBoltReload)
                    {
                        SetProp(ammo, "NumberOfMagazines", spec.NumMagazines);
                    }
                    else
                    {
                        SetProp(ammo, "MagazineCapacity", spec.MagCapacity);
                        SetProp(ammo, "NumberOfMagazines", spec.NumMagazines);
                        SetProp(ammo, "AutoReplenishMagazine", true);
                        SetProp(ammo, "AutoReplenishDelay", 1.0f);
                    }

                    if (spec.ZeroOverheat)
                    {
                        object overheat = GetProp(ffd, "OverHeat");
                        SetProp(overheat, "HeatPerBullet", 0.0f);
                    }

                    object shot = GetProp(ffd, "Shot");
                    PointerRef origPd = (PointerRef)GetProp(shot, "ProjectileData");
                    if (origPd.Type != PointerRefType.External || !bulletByGuid.ContainsKey(origPd.External.FileGuid))
                        throw new InvalidOperationException("无法定位武器原始子弹: " + spec.WeaponAsset + " FFD[" + ffdIdx + "]");

                    EbxAsset origBulletAsset = am.GetEbx(bulletByGuid[origPd.External.FileGuid]);
                    object origBullet = origBulletAsset.Objects.First(o => o.GetType().Name == "BulletEntityData");

                    // Clone vanilla BulletEntityData into an internal object of this weapon only (zero impact on other guns)
                    object clonedBullet = CloneEbxObjectIntoAsset(origBullet, weaponAsset);
                    object explosion = CreateExplosiveEntity(weaponAsset, spec);
                    SetProp(clonedBullet, "Explosion", new PointerRef(explosion));
                    SetProp(clonedBullet, "TimeToArmExplosion", 0.0f);

                    Type hitReactType = clonedBullet.GetType().GetProperty("HitReactionWeaponType").PropertyType;
                    SetProp(clonedBullet, "HitReactionWeaponType", Enum.Parse(hitReactType, "AntHitReactionWeaponType_Explosion"));

                    SetProp(shot, "ProjectileData", new PointerRef(clonedBullet));
                }

                modified.Add(new ModEntry { AssetName = spec.WeaponAsset, Asset = weaponAsset });
                Console.WriteLine("  [+] " + spec.Label);
            }

            WriteFbmod(
                outPath,
                gameHead,
                "4-Class Explosive Arsenal (SMG08/Fedorov/M1917 Infinite + Martini Bolt-Action HE)",
                "NieRMHY",
                "Gameplay",
                "1.0",
                "One explosive-ammo weapon per class: Assault SMG 08/18, Medic Fedorov Avtomat, Support M1917 MG (infinite mag + no overheat + small/medium HE splash), Scout Martini-Henry (heavy HE blast, authentic bolt-action reload preserved).",
                "https://github.com/NieRMHY/BF1-MODS",
                modified);
        }

        private static object CreateExplosiveEntity(EbxAsset targetAsset, ExplosiveWeaponSpec spec)
        {
            Type expType = TypeLibrary.GetType("VeniceExplosionEntityData");
            object exp = Activator.CreateInstance(expType);
            AssignInternalGuid(exp, targetAsset);

            SetProp(exp, "Enabled", true);
            SetProp(exp, "UnspottableTime", 1.0f);
            SetProp(exp, "IsCausingSuppression", true);
            SetProp(exp, "BlastDamage", spec.BlastDamage);
            SetProp(exp, "InnerBlastRadius", spec.InnerBlastRadius);
            SetProp(exp, "BlastRadius", spec.BlastRadius);
            SetProp(exp, "BlastImpulse", spec.BlastImpulse);
            SetProp(exp, "ShockwaveDamage", 1.0f);
            SetProp(exp, "ShockwaveRadius", spec.BlastRadius * 1.5f);
            SetProp(exp, "ShockwaveTime", 0.25f);
            SetProp(exp, "MaxOcclusionRaycastRadius", 0.5f);
            SetProp(exp, "AllowDamageToOwner", false);
            SetProp(exp, "ApplyBlastDamageToVehiclesAndCharactersInstantly", true);
            SetProp(exp, "DisableStaticEntityOcclusion", true);
            SetProp(exp, "DisableOcclusionOutsideBlastRadius", true);
            SetProp(exp, "NoFriendliesEffectOnEnabledFriendlyFire", true);
            SetProp(exp, "DetonationEffect", new PointerRef(new EbxImportReference
            {
                FileGuid = spec.FxFileGuid,
                ClassGuid = spec.FxClassGuid
            }));

            Type indType = expType.GetProperty("DamageIndicationType").PropertyType;
            SetProp(exp, "DamageIndicationType", Enum.Parse(indType, "DamageIndicationType_GiverPlayer"));

            targetAsset.AddObject(exp);
            return exp;
        }

        private static object CloneEbxObjectIntoAsset(object source, EbxAsset targetAsset)
        {
            Type t = source.GetType();
            object copy = Activator.CreateInstance(t);
            AssignInternalGuid(copy, targetAsset);

            foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || !p.CanWrite || p.Name.StartsWith("__") || p.GetIndexParameters().Length > 0)
                    continue;

                object val = p.GetValue(source);
                if (val == null)
                {
                    p.SetValue(copy, null);
                    continue;
                }

                if (val is PointerRef)
                {
                    PointerRef pr = (PointerRef)val;
                    if (pr.Type == PointerRefType.Internal && pr.Internal != null)
                    {
                        object nested = CloneEbxObjectIntoAsset(pr.Internal, targetAsset);
                        p.SetValue(copy, new PointerRef(nested));
                    }
                    else
                    {
                        p.SetValue(copy, pr);
                    }
                }
                else if (val is IList)
                {
                    IList srcList = (IList)val;
                    IList dstList = (IList)Activator.CreateInstance(val.GetType());
                    foreach (object item in srcList)
                    {
                        if (item is PointerRef)
                        {
                            PointerRef pr = (PointerRef)item;
                            if (pr.Type == PointerRefType.Internal && pr.Internal != null)
                                dstList.Add(new PointerRef(CloneEbxObjectIntoAsset(pr.Internal, targetAsset)));
                            else
                                dstList.Add(pr);
                        }
                        else
                        {
                            dstList.Add(CloneValue(item));
                        }
                    }
                    p.SetValue(copy, dstList);
                }
                else
                {
                    p.SetValue(copy, CloneValue(val));
                }
            }

            targetAsset.AddObject(copy);
            return copy;
        }

        private static object CloneValue(object val)
        {
            if (val == null) return null;
            Type t = val.GetType();
            if (t.IsValueType || t == typeof(string) || t == typeof(CString) || t == typeof(ResourceRef) || t == typeof(Guid))
                return val;

            // Plain EBX struct class (e.g. Vec3, FloatCurvePoint, etc.)
            object clone = Activator.CreateInstance(t);
            foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || !p.CanWrite || p.Name.StartsWith("__") || p.GetIndexParameters().Length > 0)
                    continue;
                object sv = p.GetValue(val);
                if (sv is IList)
                {
                    IList sl = (IList)sv;
                    IList dl = (IList)Activator.CreateInstance(sv.GetType());
                    foreach (object it in sl) dl.Add(CloneValue(it));
                    p.SetValue(clone, dl);
                }
                else
                {
                    p.SetValue(clone, CloneValue(sv));
                }
            }
            return clone;
        }

        private static void AssignInternalGuid(object obj, EbxAsset asset)
        {
            // Leave InternalId = -1 so EbxAsset.AddObject(obj) assigns the exact sequential index (objects.Count)
            MethodInfo setGuid = obj.GetType().GetMethod("SetInstanceGuid", BindingFlags.Public | BindingFlags.Instance);
            if (setGuid != null)
                setGuid.Invoke(obj, new object[] { new AssetClassGuid(Guid.Empty, -1) });
        }

        private static void WriteFbmod(
            string outPath,
            uint gameHead,
            string title,
            string author,
            string category,
            string version,
            string description,
            string link,
            List<ModEntry> ebxEntries)
        {
            var dataBlobs = new List<byte[]>();
            var ebxMeta = new List<Tuple<string, int, Sha1, long>>();

            foreach (ModEntry entry in ebxEntries)
            {
                entry.Asset.Update();
                byte[] rawEbx;
                using (MemoryStream ms = new MemoryStream())
                using (EbxBaseWriter ew = EbxBaseWriter.CreateWriter(ms))
                {
                    ew.WriteAsset(entry.Asset);
                    rawEbx = ew.ToByteArray();
                }

                byte[] compressed = Utils.CompressFile(rawEbx);
                Sha1 sha1 = Utils.GenerateSha1(compressed);
                int idx = dataBlobs.Count;
                dataBlobs.Add(compressed);
                ebxMeta.Add(Tuple.Create(entry.AssetName.ToLowerInvariant(), idx, sha1, (long)rawEbx.Length));
            }

            using (FileStream fs = new FileStream(outPath, FileMode.Create, FileAccess.Write))
            using (NativeWriter w = new NativeWriter(fs))
            {
                w.Write(FrostyMod.Magic);
                w.Write(FrostyMod.Version);
                long offsetFieldPos = w.Position;
                w.Write((ulong)0xDEADBEEFDEADBEEF);
                w.Write((uint)0xDEADBEEF);

                w.Write(ProfilesLibrary.ProfileName);
                w.Write(gameHead);

                w.WriteNullTerminatedString(title);
                w.WriteNullTerminatedString(author);
                w.WriteNullTerminatedString(category);
                w.WriteNullTerminatedString(version);
                w.WriteNullTerminatedString(description);
                w.WriteNullTerminatedString(link);

                // 5 empty embedded slots (Icon + Screenshot0..3) + N EBX resources
                w.Write(5 + ebxMeta.Count);
                foreach (string emb in new[] { "Icon", "Screenshot0", "Screenshot1", "Screenshot2", "Screenshot3" })
                {
                    w.Write((byte)ModResourceType.Embedded);
                    w.Write(-1);
                    w.WriteNullTerminatedString(emb);
                    w.Write(0); // addedBundles count
                }

                foreach (var meta in ebxMeta)
                {
                    w.Write((byte)ModResourceType.Ebx);
                    w.Write(meta.Item2);                 // resourceIndex
                    w.WriteNullTerminatedString(meta.Item1);
                    w.Write(meta.Item3);                 // sha1
                    w.Write(meta.Item4);                 // uncompressed size
                    w.Write((byte)0);                    // flags
                    w.Write(0);                          // handlerHash
                    w.WriteNullTerminatedString("");     // userData
                    w.Write(0);                          // addedBundles count
                }

                long dataOffset = w.Position;
                long blobStart = dataOffset + (dataBlobs.Count * 16L);
                long curRel = 0;
                foreach (byte[] blob in dataBlobs)
                {
                    w.Write(curRel);
                    long savePos = w.Position;
                    w.Position = blobStart + curRel;
                    w.Write(blob);
                    w.Position = savePos;
                    w.Write((long)blob.Length);
                    curRel += blob.Length;
                }

                w.Position = offsetFieldPos;
                w.Write((ulong)dataOffset);
                w.Write((uint)dataBlobs.Count);
            }

            Console.WriteLine("  [SAVED] " + outPath + " (" + new FileInfo(outPath).Length + " bytes)");
        }

        private static void VerifyFbmod(string modPath)
        {
            FrostyMod mod = new FrostyMod(modPath);
            int ebxCount = 0;
            foreach (BaseModResource res in mod.Resources)
            {
                if (res.Type == ModResourceType.Ebx && res.ResourceIndex >= 0)
                {
                    byte[] comp = mod.GetResourceData(res);
                    byte[] raw;
                    using (MemoryStream cms = new MemoryStream(comp))
                    using (CasReader cr = new CasReader(cms))
                        raw = cr.Read();
                    using (MemoryStream ms = new MemoryStream(raw))
                    using (EbxReader er = EbxReader.CreateReader(ms))
                    {
                        EbxAsset parsed = er.ReadAsset<EbxAsset>();
                        int objCount = parsed.Objects.Count();
                        if (objCount <= 0)
                            throw new InvalidDataException("回读 EBX 为空: " + res.Name);
                        Console.WriteLine("  [VERIFY OK] " + res.Name + " -> objects=" + objCount + ", deps=" + parsed.Dependencies.Count());
                    }
                    ebxCount++;
                }
            }
            if (ebxCount == 0)
                throw new InvalidDataException("未检测到任何 EBX 资源: " + modPath);
        }

        private static object GetProp(object obj, string propName)
        {
            PropertyInfo p = obj.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
            if (p == null)
                throw new MissingMemberException(obj.GetType().Name, propName);
            return p.GetValue(obj);
        }

        private static void SetProp(object obj, string propName, object value)
        {
            PropertyInfo p = obj.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
            if (p == null)
                throw new MissingMemberException(obj.GetType().Name, propName);
            if (value != null && p.PropertyType != value.GetType() && p.PropertyType.IsPrimitive)
                value = Convert.ChangeType(value, p.PropertyType);
            p.SetValue(obj, value);
        }
    }
}
