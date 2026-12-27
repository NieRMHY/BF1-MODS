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

    internal sealed class CustomModEntry
    {
        public string AssetName;
        public int HandlerHash;
        public byte[] Data;
        public Dictionary<uint, string> ExpectedLocStrings; // optional: for VerifyFbmod live round-trip decode check
    }

    internal sealed class VariantClonePresetSpec
    {
        public string WeaponUnlockAsset;    // e.g. "xpack2/gameplay/weapons/maximsmg/u_maximsmg"
        public string CloneUnlockAsset;     // Unused dual-bundle UnlockAssetBase applied ONLY when player presses V (Slot 4)
        public string WeaponNameSid;        // e.g. "ID_P_WNAME_MAXIMSMG"
        public string DisplayNameZh;        // Traditional Chinese (fs_zh_loc)
        public string DisplayNameEn;        // English (fs_us_loc)
        public bool KeepBoltReload;
        public int MagCapacity;
        public int NumMagazines;
        public bool ZeroOverheat;
        public bool LaserHitscan;
        public float HitscanSpeed;
        public bool HasExplosion;
        public uint BulletMaterialPacked;
        public uint ExplosionMaterialPacked;
        public float DirectDamageOverride;
        public float ImpactImpulseOverride;
        public float BlastDamage;
        public float InnerBlastRadius;
        public float BlastRadius;
        public float BlastImpulse;
        public float MaxOcclusionRadius;
        public float CameraShockwaveRadius;
        public Guid FxFileGuid;
        public Guid FxClassGuid;
        // AA proximity fuse (VehicleDetonation)
        public bool HasVehicleDetonation;
        public float VehicleDetonationRadius;
        public float VehicleDetonationActivationDelay;
        public bool DetonateOnTimeout;
        public float TimeToLiveOverride;
    }

    internal sealed class CloneGatedWeaponSpec
    {
        public string Label;
        public string WeaponAsset;
        public bool ClearFireLogicToggle;   // Clear FireLogicTypeArray (e.g. Fedorov) so V key triggers SwitchToCloneWeaponOnInput
        public bool ClearZeroingModes;      // Clear WeaponZeroingModifier modes (e.g. Martini-Henry, like M1903 Pedersen) so V key triggers SwitchToCloneWeaponOnInput
        public VariantClonePresetSpec[] Variants;
    }

    internal static class BuilderRunner
    {
        // All six EffectBlueprints verified in BOTH win32/levels/frontend/soldierpresentationsublevel (1818) AND win32/gameplay/weapons/bundling/weaponsbundlecommon (5)
        private static readonly Guid FxMiniFile      = new Guid("435d15f5-7d0e-40ef-8f12-427655f6800e"); // fx/weapons/grenades/fx_grenade_mini_01
        private static readonly Guid FxMiniClass     = new Guid("ff3fc93e-abc7-420e-a46d-0b373a6a9e51");
        private static readonly Guid FxSmallFile     = new Guid("f2f3e792-f0f9-4f27-827b-539f122ac3b3"); // fx/weapons/grenades/fx_grenade_frag_01
        private static readonly Guid FxSmallClass    = new Guid("7e508641-b530-43b0-89f2-f9d61b7767df");
        private static readonly Guid FxAtFile        = new Guid("7a0d0432-2644-44ba-9a3c-b735427179db"); // fx/weapons/grenades/fx_grenade_at
        private static readonly Guid FxAtClass       = new Guid("a48c40b7-5e0a-44d5-97f7-cc95cfab90ec");
        private static readonly Guid FxAtCleanFile   = new Guid("a1ade687-545d-40ec-8325-62d936c94c15"); // fx/weapons/grenades/fx_grenade_at_light (customized smokeless AT fireball!)
        private static readonly Guid FxAtCleanClass  = new Guid("1e4a5679-92f8-46bd-b956-5051706c0051");
        private static readonly Guid FxAutoLightCleanFile  = new Guid("a427958a-956d-497d-a5c2-5b936b9ec94c"); // fx/destruction/gameplay/fx_ammopouch_destruction (customized smokeless Light HE flash+sparks!)
        private static readonly Guid FxAutoLightCleanClass = new Guid("cf94bce1-7833-4053-a412-30fce11a34aa");
        private static readonly Guid FxAaCleanFile         = new Guid("cd527e24-300e-4bc9-a93c-ffd6608b7720"); // fx/destruction/gameplay/fx_bandages_destruction (customized smokeless AA Flak airburst fireball+sparks!)
        private static readonly Guid FxAaCleanClass        = new Guid("090c3967-47e3-46eb-975a-5bd3ddcd6059");
        private static readonly Guid FxMetalSparkFile  = new Guid("3be56a80-2a4b-4ee9-929d-79e0ef27e3a5"); // fx/destruction/gameplay/fx_runner_flare_destruction (customized restrained AP metal flash + flying sparks!)
        private static readonly Guid FxMetalSparkClass = new Guid("fbd00b48-9331-4fc6-9328-5bff4f917232");
        private static readonly Guid FxDynamiteFile  = new Guid("53860585-2e94-470c-b886-e1793876746f"); // fx/weapons/gadgets/fx_dynamite_01
        private static readonly Guid FxDynamiteClass = new Guid("4693f05a-9b18-4fd0-8e42-1a9572ea2632");
        private static readonly Guid FxAaFlakFile    = new Guid("0d01ce34-dd0a-4a37-a8e7-d0fb485c6795"); // fx/weapons/aa/fx_exp_l_aa
        private static readonly Guid FxAaFlakClass   = new Guid("0373fd58-ea18-4eeb-b316-bb52e1b6dff4");
        private static readonly Guid EmAtFireballFile  = new Guid("e6f394a3-d4c9-44ba-9518-932aab46a5d1"); // fx/weapons/grenades/emitters/em_atgrenade_smokeexp (Anim_FireBall_8x4, 0.2s pure fireball!)
        private static readonly Guid EmAtFireballClass = new Guid("3c2e1a72-c809-4672-849a-baf0c02adffa");
        private static readonly Guid EmAtSparks1File   = new Guid("5cf37134-ebd1-427a-8862-437a64bbf85b"); // fx/weapons/grenades/emitters/em_atgrenade_sparks (max=5, sz=5, pLife=3s huge flying AT sparks!)
        private static readonly Guid EmAtSparks1Class  = new Guid("223e893e-ee07-4e92-8020-dcf21289dde5");
        private static readonly Guid EmAtSparks2File   = new Guid("9ad232c6-c850-4b9b-aed0-999bca0917f5"); // fx/weapons/grenades/emitters/em_atgrenade_sparks_02 (max=7, sz=3, pLife=4s huge flying AT sparks wave 2!)
        private static readonly Guid EmAtSparks2Class  = new Guid("7fe937ad-8b32-4310-95e2-7006c5596af2");
        private static readonly Guid EmMetalSparksFile  = new Guid("2576af68-b545-4c71-a8d6-7bf9a55e8269"); // fx/destruction/propdest/emitters_generic/metal/em_propdest_metal_sparks_medium (Sparks_16x4_01, 50 crisp metal sparks)
        private static readonly Guid EmMetalSparksClass = new Guid("937201cb-f1f4-4c53-bb27-aa5167d0cb26");
        private static readonly Guid EmFlashBurstFile   = new Guid("e2eb0c84-8a09-40a8-8cea-01e1ffdb8706"); // fx/weapons/grenades/emitters/em_grenade_frag_smokeexp (MuzzleFlash_3p_16x4, 0.1s pure flash burst, zero smoke!)
        private static readonly Guid EmFlashBurstClass  = new Guid("468f7afa-2c24-4b7a-b8f2-0563478936f1");
        private static readonly Guid EmAaSplinterFile   = new Guid("553ab004-75fa-4ab6-84a2-8e0b1f226c9c"); // fx/weapons/aa/em_aaexp_splintershards (AA flak shrapnel splinters, zero smoke!)
        private static readonly Guid EmAaSplinterClass  = new Guid("52dd1f87-532f-4028-a7ed-c4fac46f61c8");
        private static readonly Guid EmAaDistortFile    = new Guid("2522a186-ea98-11e4-a68d-d98a096edadd"); // fx/weapons/aa/em_aaexp_blurdistortion (AA flak FireCircle shockwave distortion, zero smoke!)
        private static readonly Guid EmAaDistortClass   = new Guid("1cd56ad7-6905-ec30-8792-1cf50147ce73");
        private static readonly Guid EmTripFlamesFile   = new Guid("573ec2ba-cc66-4a06-b59a-4dcc705f2a96"); // fx/weapons/grenades/emitters/em_tripmine_det_flames (Anim_FireLick_04_8x4, 2m HDR 360-deg explosion flames, 0.3s, ZERO smoke!)
        private static readonly Guid EmTripFlamesClass  = new Guid("59cd82b1-9e8d-40cb-9a2a-bc5b64de688a");
        private static readonly Guid EmTripShockFile    = new Guid("7d0d98d8-d01e-40b5-bb8e-ad4bc4545ec7"); // fx/weapons/grenades/emitters/em_tripmine_det_distortionshock (8m crisp explosion shockwave ring, 0.25s, ZERO smoke!)
        private static readonly Guid EmTripShockClass   = new Guid("6a5353fc-ff6c-4639-b02c-2b24c5560d41");
        private static readonly Guid EmAtDebrisFile     = new Guid("30757884-5fe6-40d0-be6b-8e99cbb68231"); // fx/weapons/grenades/emitters/em_atgrenade_debris (61 glowing hot flying metal shrapnel, ZERO smoke!)
        private static readonly Guid EmAtDebrisClass    = new Guid("7500e434-2ef4-4417-9a5f-b6e806e652b9");
        private static readonly Guid SndExpAtFile       = new Guid("1405127f-5fd6-4e62-96ed-ae8573bb496c"); // sound/core/explosions/explosion_atgrenade (punchy AT Grenade boom!)
        private static readonly Guid SndExpAtClass      = new Guid("53eace7f-2699-48a7-ab6b-c0e1601c972f");
        private static readonly Guid SndExpAaFlakFile   = new Guid("d3376872-496b-11e4-adcc-a5c98dc7d51f"); // sound/core/explosions/aa_flak/explosion_aa_flak (authentic AA Flak boom!)
        private static readonly Guid SndExpAaFlakClass  = new Guid("e07a536f-be85-b302-f73e-d0ad6664aba9");

        private static PointerRef MakeExternalRef(AssetManager am, string assetName)
        {
            EbxAssetEntry entry = am.GetEbxEntry(assetName);
            if (entry == null)
                throw new InvalidOperationException("找不到外部资产: " + assetName);
            EbxAsset a = am.GetEbx(entry);
            AssetClassGuid ig = (AssetClassGuid)GetProp(a.RootObject, "__InstanceGuid");
            return new PointerRef(new EbxImportReference { FileGuid = a.FileGuid, ClassGuid = ig.ExportedGuid });
        }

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
            VerifyFbmod(airburstPath, am, frostyDir, null);

            string arsenalPath = Path.Combine(outRoot, "Explosive-Arsenal", "V0.5", "Mod", "BF1-Explosive-Arsenal-4Class.fbmod");
            Directory.CreateDirectory(Path.GetDirectoryName(arsenalPath));
            var arsenalCustomEntries = BuildExplosiveArsenal(am, frostyDir, fs.Head, arsenalPath);
            VerifyFbmod(arsenalPath, am, frostyDir, arsenalCustomEntries);

            string vehiclesPath = Path.Combine(outRoot, "Vehicles-Unlimited", "V0.5", "Mod", "BF1-Vehicles-Unlimited-NoCD.fbmod");
            Directory.CreateDirectory(Path.GetDirectoryName(vehiclesPath));
            BuildVehiclesUnlimitedMod(am, fs.Head, vehiclesPath);
            VerifyFbmod(vehiclesPath, am, frostyDir, null);

            Console.WriteLine("\n[SUCCESS] 全部 .fbmod 构建并回读校验通过！");
        }

        private static void SetHighAngleMortarPitchScale(object shot)
        {
            // Keep barrel strictly in high-angle 68..85 deg regime so cone dispersion projects as a near-circle (0.77..0.98)
            // instead of collapsing into a flat horizontal line at 45 deg (where dR/dTheta = cos(90) = 0)!
            IList scaleList = (IList)GetProp(shot, "InitialSpeedScaleByPitch");
            float[] pitches = new[] { 68.0f, 76.5f, 85.0f };
            float[] scales = new[] { 1.0f, 0.75f, 0.50f };
            if (scaleList.Count < 3)
                throw new InvalidOperationException("InitialSpeedScaleByPitch 长度不足 3: " + scaleList.Count);
            for (int i = 0; i < 3; i++)
            {
                object item = scaleList[i];
                SetProp(item, "Pitch", pitches[i]);
                object vec = GetProp(item, "InitialSpeedScale");
                SetProp(vec, "x", 1.0f);
                SetProp(vec, "y", 1.0f);
                SetProp(vec, "z", scales[i]);
                SetProp(item, "InitialSpeedScale", vec);
                scaleList[i] = item;
            }
        }

        private static void BuildAirburstMortarV2(AssetManager am, uint gameHead, string outPath)
        {
            Console.WriteLine("\n=== 构建 Mod 1: BF1-Airburst-Frag-40-Pro.fbmod (v2.3 圆形高抛空爆 + 234mm 攻城重炮) ===");
            var modified = new List<ModEntry>();

            // 1. mortar_airburst: 20 pure airburst shells, high-angle 68..85 deg circular carpet (~110-140m round zone at 230m max range,
            //    depth/width = 0.77..0.98 instead of 0.09 flat line!), v0=207.5 + g=-130 (1.59-2.96s flight), 6.5 deg spread, 0.25s SpawnDelay
            {
                string name = "gameplay/gadgets/support/mortar/mortar_airburst";
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(name));
                object ffd = asset.Objects.First(o => o.GetType().Name == "FiringFunctionData");

                object disp = GetProp(ffd, "WeaponDispersion");
                foreach (string dname in new[] { "StandDispersion", "CrouchDispersion", "ProneDispersion" })
                {
                    object sub = GetProp(disp, dname);
                    SetProp(sub, "MinAngle", 6.5f);
                    SetProp(sub, "MaxAngle", 6.5f);
                }

                object shot = GetProp(ffd, "Shot");
                object initSpd = GetProp(shot, "InitialSpeed");
                SetProp(initSpd, "z", 207.5f); // 68 deg: 207.5^2 * sin(136) / 130 ≈ 230.1m; 85 deg: (103.75)^2 * sin(170) / 130 ≈ 14.4m
                SetHighAngleMortarPitchScale(shot);
                SetProp(shot, "SpawnDelay", 0.25f);
                SetProp(shot, "NumberOfBulletsPerShell", 20);

                object fireLogic = GetProp(ffd, "FireLogic");
                SetProp(fireLogic, "RateOfFire", 45.0f);
                SetProp(fireLogic, "RateOfFireForBurst", 45.0f);

                object ammo = GetProp(ffd, "Ammo");
                SetProp(ammo, "MagazineCapacity", 99);
                SetProp(ammo, "AutoReplenishMagazine", true);
                SetProp(ammo, "AutoReplenishDelay", 1.0f);

                modified.Add(new ModEntry { AssetName = name, Asset = asset });
                Console.WriteLine("  [+] " + name + ": 20发纯空爆破片, 高抛圆形弹道(68°~85°), InitialSpeed.z=207.5(~230m, 1.6~2.96s), 扩散=6.5°(110~140m圆盘), 备弹=99");
            }

            // 2. mortar_projectile_airburst: g=-130 for 68..85 deg circular arc, 0.3s quick arming fuse,
            //    7m high airburst detonation (Transform.trans.y: 3m -> 7m) with 3D-compensated 10.5m/17m blast sphere + no self damage
            {
                string name = "gameplay/gadgets/support/mortar/mortar_projectile_airburst";
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(name));
                object bullet = asset.Objects.First(o => o.GetType().Name == "BulletEntityData");
                SetProp(bullet, "Gravity", -130.0f);
                SetProp(bullet, "TimeToArmExplosion", 0.3f);
                SetProp(bullet, "TimeToLive", 15.0f);

                foreach (object exp in asset.Objects.Where(o => o.GetType().Name == "VeniceExplosionEntityData"))
                {
                    float dmg = Convert.ToSingle(GetProp(exp, "BlastDamage"));
                    if (dmg > 0.0f)
                    {
                        SetProp(exp, "InnerBlastRadius", 10.5f); // at h=7m -> ground full-dmg radius ≈ 7.8m
                        SetProp(exp, "BlastRadius", 17.0f);      // at h=7m -> ground outer splash radius ≈ 15.5m
                        SetProp(exp, "BlastDamage", 85.0f);
                        SetProp(exp, "MaxOcclusionRaycastRadius", 2.5f);
                        SetProp(exp, "AllowDamageToOwner", false);
                        SetProp(exp, "UseEntityTransformForDetonationEffect", true);
                        object tr = GetProp(exp, "Transform");
                        object trans = GetProp(tr, "trans");
                        SetProp(trans, "y", 7.0f);
                        SetProp(tr, "trans", trans);
                        SetProp(exp, "Transform", tr);
                    }
                }

                modified.Add(new ModEntry { AssetName = name, Asset = asset });
                Console.WriteLine("  [+] " + name + ": Gravity=-130, 引信解除保险=0.3s, 空爆高度=7m, 爆炸球=85dmg (10.5m/17m, 地面7.8m/15.5m), 防自伤");
            }

            // 2a. Support HE Mortar -> 234mm BL 9.2" Siege Howitzer / 240mm Armored Train Super-Heavy Mortar (1 heavy shell per shot!)
            {
                string name = "gameplay/gadgets/support/mortar/mortar_he_firing";
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(name));
                object ffd = asset.Objects.First(o => o.GetType().Name == "FiringFunctionData");

                object disp = GetProp(ffd, "WeaponDispersion");
                foreach (string dname in new[] { "StandDispersion", "CrouchDispersion", "ProneDispersion" })
                {
                    object sub = GetProp(disp, dname);
                    SetProp(sub, "MinAngle", 0.5f);
                    SetProp(sub, "MaxAngle", 1.0f);
                }

                object shot = GetProp(ffd, "Shot");
                object initSpd = GetProp(shot, "InitialSpeed");
                SetProp(initSpd, "z", 207.5f);
                SetHighAngleMortarPitchScale(shot);
                SetProp(shot, "SpawnDelay", 0.25f);
                SetProp(shot, "NumberOfBulletsPerShell", 1);

                object fireLogic = GetProp(ffd, "FireLogic");
                SetProp(fireLogic, "RateOfFire", 40.0f);
                SetProp(fireLogic, "RateOfFireForBurst", 40.0f);

                object ammo = GetProp(ffd, "Ammo");
                SetProp(ammo, "MagazineCapacity", 99);
                SetProp(ammo, "AutoReplenishMagazine", true);
                SetProp(ammo, "AutoReplenishDelay", 1.0f);

                modified.Add(new ModEntry { AssetName = name, Asset = asset });
                Console.WriteLine("  [+] " + name + ": 单发 234mm BL 9.2/列车超重攻城炮, 精准散布 0.5°~1.0°, 射程 ~230m, 备弹=99");
            }
            {
                string name = "gameplay/gadgets/support/mortar/mortar_projectile_frag";
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(name));
                object bullet = asset.Objects.First(o => o.GetType().Name == "BulletEntityData");
                SetProp(bullet, "Gravity", -130.0f);
                SetProp(bullet, "TimeToArmExplosion", 0.3f);
                SetProp(bullet, "TimeToLive", 15.0f);
                SetProp(bullet, "StartDamage", 150.0f);
                SetProp(bullet, "EndDamage", 150.0f);
                SetProp(bullet, "ImpactImpulse", 7000.0f);
                object bMat = GetProp(bullet, "MaterialPair");
                SetProp(bMat, "Packed", 1007779840u); // Heavy artillery armor-piercing shell material (BL 9.2" / Armored Train / Dreadnought)
                SetProp(bullet, "MaterialPair", bMat);
                SetProp(bullet, "TrailEffect", MakeExternalRef(am, "fx/weapons/trail/fx_smoketrail_commanderartillery"));

                foreach (object exp in asset.Objects.Where(o => o.GetType().Name == "VeniceExplosionEntityData"))
                {
                    float dmg = Convert.ToSingle(GetProp(exp, "BlastDamage"));
                    if (dmg > 0.0f)
                    {
                        SetProp(exp, "BlastDamage", 120.0f);
                        SetProp(exp, "InnerBlastRadius", 5.0f);
                        SetProp(exp, "BlastRadius", 12.0f);
                        SetProp(exp, "BlastImpulse", 3000.0f);
                        SetProp(exp, "ShockwaveRadius", 20.0f);
                        SetProp(exp, "ShockwaveImpulse", 800.0f);
                        SetProp(exp, "CameraShockwaveRadius", 2.5f);
                        SetProp(exp, "MaxOcclusionRaycastRadius", 2.0f);
                        SetProp(exp, "AllowDamageToOwner", false);
                        object eMat = GetProp(exp, "MaterialPair");
                        SetProp(eMat, "Packed", 946503680u); // Exact BL 9.2" / Armored Train XL giant crater & building collapse material!
                        SetProp(exp, "MaterialPair", eMat);
                        SetProp(exp, "DetonationEffect", MakeExternalRef(am, "sound/core/explosions/sfx_explosion_medium"));
                    }
                }

                modified.Add(new ModEntry { AssetName = name, Asset = asset });
                Console.WriteLine("  [+] " + name + ": 234mm 攻城重炮弹头 (直击150+爆炸120, 5m/12m超大弹坑材质946503680, 重炮尾烟, 全图双Bundle防崩)");
            }

            // 2b. mortar_smoke_firing & mortar_projectile_smoke: keep Smoke secondary slot synced with 68..85 deg & ~230m arc
            {
                string name = "gameplay/gadgets/support/mortar/mortar_smoke_firing";
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(name));
                object ffd = asset.Objects.First(o => o.GetType().Name == "FiringFunctionData");
                object shot = GetProp(ffd, "Shot");
                object initSpd = GetProp(shot, "InitialSpeed");
                SetProp(initSpd, "z", 207.5f);
                SetHighAngleMortarPitchScale(shot);
                SetProp(shot, "SpawnDelay", 0.25f);
                modified.Add(new ModEntry { AssetName = name, Asset = asset });
                Console.WriteLine("  [+] " + name + ": 烟雾弹同步高抛 68°~85° (~230m)");
            }
            {
                string name = "gameplay/gadgets/support/mortar/mortar_projectile_smoke";
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(name));
                object proj = asset.Objects.FirstOrDefault(o => o.GetType().Name == "BulletEntityData" || o.GetType().Name == "GrenadeEntityData" || o.GetType().Name == "ProjectileEntityData");
                if (proj != null)
                {
                    SetProp(proj, "TimeToLive", 15.0f);
                    try { SetProp(proj, "Gravity", -130.0f); } catch { }
                    modified.Add(new ModEntry { AssetName = name, Asset = asset });
                    Console.WriteLine("  [+] " + name + ": Gravity=-130, TimeToLive=15s");
                }
            }

            // 2c. indirectfire_mortar: keep MinAngle=0.2 (so minimap center Hit Icon stays crisp & visible) with faster reticle convergence
            {
                string name = "gameplay/gadgets/support/mortar/indirectfire_mortar";
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(name));
                object ifd = asset.Objects.First(o => o.GetType().Name == "IndirectFireWeaponData");
                object idisp = GetProp(ifd, "Dispersion");
                SetProp(idisp, "MinAngle", 0.2f);
                SetProp(idisp, "MaxAngle", 3.5f);
                SetProp(idisp, "DispersionFiring", 1.0f);
                SetProp(idisp, "DispersionDeployment", 0.2f);
                SetProp(idisp, "DecreasePerSecond", 2.0f);
                modified.Add(new ModEntry { AssetName = name, Asset = asset });
                Console.WriteLine("  [+] " + name + ": 小地图准星快速收敛 (Min=0.2°/Max=3.5°, 保持中心红点清晰)");
            }

            // 2d. mortar_deployed, mortar_deployed_he, mortar_deployed_preview:
            //     - Switch AimArtillery preset Index 3 (125m/scale 30) -> Index 1 (300m/scale 75) + raise overhead camera 70 -> 105m
            //     - Tilt WeaponComponentData base angle 65 deg -> 76.5 deg and tighten AimingConstraint -20..+20 -> -8.5..+8.5
            //       so barrel stays in high-angle 68..85 deg regime (circular spread at all ranges!)
            foreach (string mdName in new[] {
                "gameplay/gadgets/support/mortar/mortar_deployed",
                "gameplay/gadgets/support/mortar/mortar_deployed_he",
                "gameplay/gadgets/support/mortar/mortar_deployed_preview"
            })
            {
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(mdName));
                bool isPreview = mdName.EndsWith("_preview", StringComparison.OrdinalIgnoreCase);

                object iface = asset.Objects.First(o => o.GetType().Name == "InterfaceDescriptorData");
                IList fields = (IList)GetProp(iface, "Fields");
                int patchedFields = 0;
                for (int i = 0; i < fields.Count; i++)
                {
                    object f = fields[i];
                    string fname = "" + GetProp(f, "Name");
                    if (fname == "0xf79143d0")
                    {
                        SetProp(f, "Value", (CString)"Int32 1");
                        fields[i] = f;
                        patchedFields++;
                    }
                    else if (fname == "0xf79143d5")
                    {
                        SetProp(f, "Value", (CString)"LinearTransform ((0.99,0,0),(0,1,0),(0,0,0.99),(1,105,1))");
                        fields[i] = f;
                        patchedFields++;
                    }
                    else if (fname == "0xf79143d6")
                    {
                        SetProp(f, "Value", (CString)"Float32 28");
                        fields[i] = f;
                        patchedFields++;
                    }
                    else if (!isPreview && fname == "0xf79143d4")
                    {
                        SetProp(f, "Value", (CString)"Float32 3.5");
                        fields[i] = f;
                        patchedFields++;
                    }
                }
                if (patchedFields < 3)
                    throw new InvalidOperationException("未在 " + mdName + " 中找到完整的 AimArtillery 参数字段 (patched=" + patchedFields + ")");

                int patchedFrc = 0;
                foreach (object frc in asset.Objects.Where(o => o.GetType().Name == "FloatRangeConverterEntityData"))
                {
                    string realm = "" + GetProp(frc, "Realm");
                    float outEnd = Convert.ToSingle(GetProp(frc, "OutEnd"));
                    if (realm == "Realm_Client" && Math.Abs(outEnd - 70.0f) < 1.0f)
                    {
                        SetProp(frc, "InStart", -46.0f);
                        SetProp(frc, "InEnd", -29.0f);
                        SetProp(frc, "OutStart", 12.0f);
                        SetProp(frc, "OutEnd", 105.0f);
                        patchedFrc++;
                    }
                }

                // Tilt tube base from 65 deg -> 76.5 deg and set pitch constraint -8.5..+8.5 => true elevation 68..85 deg
                int patchedWcd = 0;
                foreach (object wcd in asset.Objects.Where(o => o.GetType().Name == "WeaponComponentData"))
                {
                    object tr = GetProp(wcd, "Transform");
                    object up = GetProp(tr, "up");
                    object fwd = GetProp(tr, "forward");
                    SetProp(up, "x", 0.0f);
                    SetProp(up, "y", 0.2334454f);
                    SetProp(up, "z", -0.9723699f);
                    SetProp(fwd, "x", 0.0f);
                    SetProp(fwd, "y", 0.9723699f);
                    SetProp(fwd, "z", 0.2334454f);
                    SetProp(tr, "up", up);
                    SetProp(tr, "forward", fwd);
                    SetProp(wcd, "Transform", tr);
                    patchedWcd++;
                }

                int patchedAc = 0;
                foreach (object acObj in asset.Objects.Where(o => o.GetType().Name == "AimingConstraintEntityData"))
                {
                    object ac = GetProp(acObj, "AimingConstraints");
                    SetProp(ac, "MinPitch", -8.5f);
                    SetProp(ac, "MaxPitch", 8.5f);
                    SetProp(acObj, "AimingConstraints", ac);
                    patchedAc++;
                }

                modified.Add(new ModEntry { AssetName = mdName, Asset = asset });
                Console.WriteLine("  [+] " + mdName + ": 小地图 Int32 1(300m/缩放75), 俯视镜头 105m, 高抛管角 76.5°±8.5°(68°~85°) (fields=" + patchedFields + ", frc=" + patchedFrc + ", wcd=" + patchedWcd + ", ac=" + patchedAc + ")");
            }

            // 3. mortar & mortar_he gadget deploy: 45s -> 1s ultra-fast redeploy cooldown + 99 deploy charges (both Airburst & HE!)
            foreach (string gName in new[] { "gameplay/gadgets/support/mortar/mortar", "gameplay/gadgets/support/mortar/mortar_he" })
            {
                EbxAsset asset = am.GetEbx(am.GetEbxEntry(gName));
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

                modified.Add(new ModEntry { AssetName = gName, Asset = asset });
                Console.WriteLine("  [+] " + gName + ": 部署CD 45s -> 1s, 次数=99, DeployTime=0");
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
                "Airburst Mortar 20 Circular + 234mm Siege HE Mortar Pro",
                "NieRMHY (based on maniac1um/BF1-MODS)",
                "Gameplay",
                "2.3",
                "Airburst Mortar: 20-pellet high-angle (68-85 deg) circular ~110-140m carpet, 7m airburst (10.5m/17m blast), ~230m range. HE Mortar: single 234mm BL 9.2/Train Siege shell (150 direct + 120 blast, 5m/12m XL crater). Both calibrated to 300m/scale-75 minimap with 1s deploy CD.",
                "https://github.com/NieRMHY/BF1-MODS",
                modified);
        }

        private static uint HashLocSid(string sid)
        {
            uint num = uint.MaxValue;
            for (int i = 0; i < sid.Length; i++)
                num = (uint)sid[i] + 33u * num;
            return num;
        }

        private static List<ushort> ReadLocHistogram(AssetManager am, string locAssetName)
        {
            EbxAsset locAsset = am.GetEbx(am.GetEbxEntry(locAssetName));
            Guid hc = (Guid)GetProp(locAsset.RootObject, "HistogramChunk");
            byte[] histRaw;
            using (Stream s = am.GetChunk(am.GetChunkEntry(hc)))
            using (MemoryStream ms = new MemoryStream())
            {
                s.CopyTo(ms);
                histRaw = ms.ToArray();
            }
            var list = new List<ushort>();
            using (NativeReader nr = new NativeReader(new MemoryStream(histRaw)))
            {
                nr.ReadUInt();
                uint size = nr.ReadUInt();
                nr.ReadUInt();
                long cnt = (long)size / 2;
                for (int i = 0; i < cnt; i++)
                    list.Add(nr.ReadUShort());
            }
            return list;
        }

        private static string DecodeLocBytes(byte[] raw, List<ushort> hist)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < raw.Length; i++)
            {
                byte b = raw[i];
                if (b < 0x80)
                {
                    sb.Append((char)b);
                }
                else
                {
                    ushort v = hist[b];
                    if (v >= 0x80)
                    {
                        sb.Append((char)v);
                    }
                    else if (i + 1 < raw.Length)
                    {
                        byte b2 = raw[++i];
                        if (b2 >= 0x80)
                        {
                            int idx = (b2 - 0x80) + (v << 7);
                            sb.Append(idx < hist.Count ? (char)hist[idx] : '?');
                        }
                    }
                }
            }
            return sb.ToString();
        }

        private static CustomModEntry BuildLocPatchEntry(AssetManager am, Assembly fsLocAsm, string locAssetName, Dictionary<string, string> sidToText)
        {
            List<ushort> hist = ReadLocHistogram(am, locAssetName);
            var supportedChars = new HashSet<char>(hist.Select(u => (char)u));

            Type modAssetType = fsLocAsm.GetType("FsLocalizationPlugin.ModifiedFsLocalizationAsset");
            if (modAssetType == null)
                throw new InvalidOperationException("FsLocalizationPlugin.dll 中缺少 ModifiedFsLocalizationAsset 类型");

            object modAsset = Activator.CreateInstance(modAssetType);
            MethodInfo addStr = modAssetType.GetMethod("AddString", BindingFlags.Public | BindingFlags.Instance);
            MethodInfo saveMethod = modAssetType.GetMethod("Save", BindingFlags.Public | BindingFlags.Instance);

            var expected = new Dictionary<uint, string>();
            foreach (var kv in sidToText)
            {
                foreach (char c in kv.Value)
                {
                    if (c >= 0x80 && !supportedChars.Contains(c))
                        throw new InvalidOperationException("本地化码表 " + locAssetName + " 不支持字符 '" + c + "' (U+" + ((int)c).ToString("X4") + ")，词条: " + kv.Key + " -> " + kv.Value);
                }
                uint hash = HashLocSid(kv.Key);
                addStr.Invoke(modAsset, new object[] { hash, kv.Value });
                expected[hash] = kv.Value;
            }

            byte[] rawModData = (byte[])saveMethod.Invoke(modAsset, null);
            return new CustomModEntry
            {
                AssetName = locAssetName.ToLowerInvariant(),
                HandlerHash = Frosty.Hash.Fnv1.HashString("fsuitextdatabase"),
                Data = rawModData,
                ExpectedLocStrings = expected
            };
        }

        private static List<CustomModEntry> BuildExplosiveArsenal(AssetManager am, string frostyDir, uint gameHead, string outPath)
        {
            Console.WriteLine("\n=== 构建 Mod 2: BF1-Explosive-Arsenal-4Class.fbmod (v2.8 轻爆/防空真无烟爆炸火球焰浪+0拆墙0拆掩体0弹坑) ===");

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

            // Two unused Singleplayer campaign UnlockAssets verified in BOTH bundles 5 & 1818 (never equipped by MP players or Bots!)
            const string CloneUnlockA = "gameplay/weapons/sidearms/lancasterhowdah/u_lancasterhowdah_sp_anzac";
            const string CloneUnlockB = "gameplay/weapons/singleaction/winchesterm1895/u_winchesterm1895_sp_rebel";
            const int InputConceptFireModeV = -1145593149; // Native BF1 'V' key used by BAR M1918A2, General Liu, Burton LMR, M1903 Experimental

            var weaponSpecs = new[]
            {
                new CloneGatedWeaponSpec
                {
                    Label = "突击兵 · SMG 08/18 (Slot 0 100%原版防Bot；按V切换超能态，局内切变体换流派)",
                    WeaponAsset = "xpack2/gameplay/weapons/maximsmg/maximsmg",
                    Variants = new[]
                    {
                        new VariantClonePresetSpec
                        {
                            WeaponUnlockAsset = "xpack2/gameplay/weapons/maximsmg/u_maximsmg",
                            CloneUnlockAsset = CloneUnlockA,
                            WeaponNameSid = "ID_P_WNAME_MAXIMSMG",
                            DisplayNameZh = "SMG 08/18 原廠 [V:無限輕爆]",
                            DisplayNameEn = "SMG 08/18 Factory [V:Light HE]",
                            MagCapacity = 999, NumMagazines = 99, ZeroOverheat = true,
                            HasExplosion = true,
                            BulletMaterialPacked = 1125220352u,    // Row 53 (54-surface NeverPenetrate trigger, clean b2=17, Craters=NONE) + 0.1 direct dmg (<thresh 2 on all cover!)
                            ExplosionMaterialPacked = 3263004672u, // Row 151 K-Bullet AP: Tank 1.2~2.5x, Car 3x, Plane 2~4x, Soldier 1.78x, ZERO walls/cover/craters!
                            DirectDamageOverride = 0.1f, ImpactImpulseOverride = 10.0f,
                            BlastDamage = 45.0f, InnerBlastRadius = 1.2f, BlastRadius = 2.5f, BlastImpulse = 350.0f,
                            MaxOcclusionRadius = 0.5f, CameraShockwaveRadius = 0.0f,
                            FxFileGuid = FxAutoLightCleanFile, FxClassGuid = FxAutoLightCleanClass // Smokeless rapid-fire flash + compact fireball + sparks (Enable=True!)
                        },
                        new VariantClonePresetSpec
                        {
                            WeaponUnlockAsset = "xpack2/gameplay/weapons/maximsmg/u_maximsmg_wep_accuracy",
                            CloneUnlockAsset = CloneUnlockB,
                            WeaponNameSid = "ID_P_WNAME_MAXIMSMG_ACC",
                            DisplayNameZh = "SMG 08/18 瞄準鏡 [V:重爆拆牆]",
                            DisplayNameEn = "SMG 08/18 Optical [V:Heavy Demo]",
                            MagCapacity = 999, NumMagazines = 99, ZeroOverheat = true,
                            HasExplosion = true,
                            BulletMaterialPacked = 1007779840u,    // Heavy AP Shell (NeverPenetrate + Tank AP + Craters=NONE)
                            ExplosionMaterialPacked = 2482208768u, // Row 115 20mm Becker (thresh=2: Tank 1.0~1.5x, Car 1.8~2.0x, Plane 2~5x, Walls 2.5x, ZERO terrain craters!)
                            BlastDamage = 85.0f, InnerBlastRadius = 2.0f, BlastRadius = 4.5f, BlastImpulse = 700.0f,
                            MaxOcclusionRadius = 1.0f, CameraShockwaveRadius = 0.0f,
                            FxFileGuid = FxAtCleanFile, FxClassGuid = FxAtCleanClass
                        }
                    }
                },
                new CloneGatedWeaponSpec
                {
                    Label = "医疗兵 · Fedorov Avtomat 费德洛夫 (Slot 0 100%原版防Bot；按V切换超能态)",
                    WeaponAsset = "xpack2/gameplay/weapons/fedorovavtomat/fedorovavtomat",
                    ClearFireLogicToggle = true,
                    Variants = new[]
                    {
                        new VariantClonePresetSpec
                        {
                            WeaponUnlockAsset = "xpack2/gameplay/weapons/fedorovavtomat/u_fedorovavtomat_wep_trench",
                            CloneUnlockAsset = CloneUnlockA,
                            WeaponNameSid = "ID_P_WNAME_FEDOROV_TRENCH",
                            DisplayNameZh = "費德洛夫 壕溝戰 [V:無限輕爆]",
                            DisplayNameEn = "Fedorov Trench [V:Light HE]",
                            MagCapacity = 999, NumMagazines = 99, ZeroOverheat = false,
                            HasExplosion = true,
                            BulletMaterialPacked = 1125220352u,    // Row 53 (54-surface NeverPenetrate trigger, clean b2=17, Craters=NONE) + 0.1 direct dmg (<thresh 2 on all cover!)
                            ExplosionMaterialPacked = 3263004672u, // Row 151 K-Bullet AP: Tank 1.2~2.5x, Car 3x, Plane 2~4x, Soldier 1.78x, ZERO walls/cover/craters!
                            DirectDamageOverride = 0.1f, ImpactImpulseOverride = 10.0f,
                            BlastDamage = 60.0f, InnerBlastRadius = 1.8f, BlastRadius = 3.5f, BlastImpulse = 550.0f,
                            MaxOcclusionRadius = 0.5f, CameraShockwaveRadius = 0.0f,
                            FxFileGuid = FxAutoLightCleanFile, FxClassGuid = FxAutoLightCleanClass // Smokeless rapid-fire flash + compact fireball + sparks (Enable=True!)
                        },
                        new VariantClonePresetSpec
                        {
                            WeaponUnlockAsset = "xpack2/gameplay/weapons/fedorovavtomat/u_fedorovavtomat_wep_range",
                            CloneUnlockAsset = CloneUnlockB,
                            WeaponNameSid = "ID_P_WNAME_FEDOROV_RANGE",
                            DisplayNameZh = "費德洛夫 瞄準鏡 [V:重爆拆牆]",
                            DisplayNameEn = "Fedorov Optical [V:Heavy Demo]",
                            MagCapacity = 999, NumMagazines = 99, ZeroOverheat = false,
                            HasExplosion = true,
                            BulletMaterialPacked = 1007779840u,    // Heavy AP Shell (Craters=NONE)
                            ExplosionMaterialPacked = 2482208768u, // Row 115 20mm Becker (thresh=2: Tank 1.0~1.5x, Walls 2.5x, ZERO terrain craters!)
                            BlastDamage = 95.0f, InnerBlastRadius = 2.2f, BlastRadius = 5.0f, BlastImpulse = 800.0f,
                            MaxOcclusionRadius = 1.0f, CameraShockwaveRadius = 0.0f,
                            FxFileGuid = FxAtCleanFile, FxClassGuid = FxAtCleanClass
                        }
                    }
                },
                new CloneGatedWeaponSpec
                {
                    Label = "支援兵 · M1917 MG 勃朗宁 (Slot 0 100%原版防Bot；轻量化按V轻爆，望远镜按V防空高射)",
                    WeaponAsset = "xpack3/gameplay/weapons/browningm1917/browningm1917",
                    Variants = new[]
                    {
                        new VariantClonePresetSpec
                        {
                            WeaponUnlockAsset = "xpack3/gameplay/weapons/browningm1917/u_browningm1917",
                            CloneUnlockAsset = CloneUnlockA,
                            WeaponNameSid = "ID_P_WNAME_BROWNINGM1917",
                            DisplayNameZh = "M1917 輕量化 [V:無限輕爆]",
                            DisplayNameEn = "M1917 Low Weight [V:Light HE]",
                            MagCapacity = 999, NumMagazines = 99, ZeroOverheat = true,
                            HasExplosion = true,
                            BulletMaterialPacked = 1125220352u,    // Row 53 (54-surface NeverPenetrate trigger, clean b2=17, Craters=NONE) + 0.1 direct dmg (<thresh 2 on all cover!)
                            ExplosionMaterialPacked = 3263004672u, // Row 151 K-Bullet AP: Tank 1.2~2.5x, Car 3x, Plane 2~4x, Soldier 1.78x, ZERO walls/cover/craters!
                            DirectDamageOverride = 0.1f, ImpactImpulseOverride = 10.0f,
                            BlastDamage = 45.0f, InnerBlastRadius = 1.2f, BlastRadius = 2.5f, BlastImpulse = 350.0f,
                            MaxOcclusionRadius = 0.5f, CameraShockwaveRadius = 0.0f,
                            FxFileGuid = FxAutoLightCleanFile, FxClassGuid = FxAutoLightCleanClass // Smokeless rapid-fire flash + compact fireball + sparks (Enable=True!)
                        },
                        new VariantClonePresetSpec
                        {
                            WeaponUnlockAsset = "xpack3/gameplay/weapons/browningm1917/u_browningm1917_wep_suppression",
                            CloneUnlockAsset = CloneUnlockB,
                            WeaponNameSid = "ID_P_WNAME_BROWNINGM1917_TELESCOPIC",
                            DisplayNameZh = "M1917 望遠瞄具 [V:防空高射]",
                            DisplayNameEn = "M1917 Telescopic [V:AA Flak]",
                            MagCapacity = 999, NumMagazines = 99, ZeroOverheat = true,
                            HasExplosion = true,
                            BulletMaterialPacked = 1125220352u,    // Row 53 (54-surface NeverPenetrate trigger, clean b2=17, Craters=NONE) + 0.1 direct dmg (<thresh 2 on all cover!)
                            ExplosionMaterialPacked = 3263004672u, // Row 151 K-Bullet AP: Plane 2~4x=110~220, Car 3x=165, Tank 1.2~2.5x=66~137, Soldier 1.78x=98, ZERO walls/cover/craters!
                            DirectDamageOverride = 0.1f, ImpactImpulseOverride = 10.0f,
                            BlastDamage = 55.0f, InnerBlastRadius = 6.0f, BlastRadius = 10.0f, BlastImpulse = 250.0f,
                            MaxOcclusionRadius = 1.0f, CameraShockwaveRadius = 0.0f,
                            FxFileGuid = FxAaCleanFile, FxClassGuid = FxAaCleanClass, // Smokeless sky AA airburst fireball + sparks + shrapnel + shockwave + AA Flak sound (750m visibility, Enable=True, ZERO black smoke!)
                            HasVehicleDetonation = true,
                            VehicleDetonationRadius = 3.5f,
                            VehicleDetonationActivationDelay = 0.025f, // ~20.5m safety at 820m/s
                            DetonateOnTimeout = true,
                            TimeToLiveOverride = 1.5f                  // ~1230m max sky flak burst
                        }
                    }
                },
                new CloneGatedWeaponSpec
                {
                    Label = "侦察兵 · Martini-Henry 马提尼-亨利 (Slot 0 100%原版防Bot；步兵按V=234mm无烟攻城，狙击手按V=克制穿甲微爆0拆墙0弹坑)",
                    WeaponAsset = "gameplay/weapons/singleaction/martinihenry/martinihenry",
                    ClearZeroingModes = true,
                    Variants = new[]
                    {
                        new VariantClonePresetSpec
                        {
                            WeaponUnlockAsset = "gameplay/weapons/singleaction/martinihenry/u_martinihenry",
                            CloneUnlockAsset = CloneUnlockA,
                            WeaponNameSid = "ID_P_WNAME_MARTINIHENRY",
                            DisplayNameZh = "馬提尼·亨利 步兵 [V:234mm攻城]",
                            DisplayNameEn = "Martini-Henry Inf [V:234mm Siege]",
                            KeepBoltReload = true, MagCapacity = 1, NumMagazines = 200,
                            LaserHitscan = true, HitscanSpeed = 3500.0f,
                            HasExplosion = true,
                            BulletMaterialPacked = 1007779840u,    // Heavy AP Shell
                            ExplosionMaterialPacked = 946503680u,  // 234mm BL 9.2" / Armored Train XL Crater + 1.0x all soldiers/elites + 4x Tank + 10x Wall Collapse!
                            DirectDamageOverride = 320.0f, ImpactImpulseOverride = 5000.0f,
                            BlastDamage = 220.0f, InnerBlastRadius = 5.0f, BlastRadius = 11.0f, BlastImpulse = 2500.0f,
                            MaxOcclusionRadius = 2.0f, CameraShockwaveRadius = 2.0f,
                            FxFileGuid = FxAtCleanFile, FxClassGuid = FxAtCleanClass // Smokeless pure AT Grenade Fireball + Sparks + Flash + Boom!
                        },
                        new VariantClonePresetSpec
                        {
                            WeaponUnlockAsset = "gameplay/weapons/singleaction/martinihenry/u_martinihenry_wep_longrange",
                            CloneUnlockAsset = CloneUnlockB,
                            WeaponNameSid = "ID_P_WNAME_MARTINIHENRY_LONG",
                            DisplayNameZh = "馬提尼·亨利 狙擊手 [V:穿甲微爆]",
                            DisplayNameEn = "Martini-Henry Sniper [V:AP Spark]",
                            KeepBoltReload = true, MagCapacity = 1, NumMagazines = 200,
                            LaserHitscan = true, HitscanSpeed = 3500.0f,
                            HasExplosion = true,
                            BulletMaterialPacked = 1132298240u,    // Row 53 (ArmoredTrain AA explosive bullet: NP=True on all 54 soldier/world surfaces, 0 concrete, 0 craters) + r2=96 K-Bullet metal impact!
                            ExplosionMaterialPacked = 3263004672u, // Row 151 K-Bullet AP: 1.78x Soldier, 1.2x/2.5x Tank, 1.8~3x LightVeh, 2~4x Plane, ZERO walls, ZERO craters!
                            DirectDamageOverride = 40.0f, ImpactImpulseOverride = 500.0f,
                            BlastDamage = 200.0f, InnerBlastRadius = 2.5f, BlastRadius = 5.5f, BlastImpulse = 500.0f,
                            MaxOcclusionRadius = 1.2f, CameraShockwaveRadius = 0.5f,
                            FxFileGuid = FxMetalSparkFile, FxClassGuid = FxMetalSparkClass // Smokeless AT Grenade 0.2s pure fireball + double huge flying sparks + metal sparks + AT boom, ZERO smoke!
                        }
                    }
                }
            };

            Type wmdType = TypeLibrary.GetType("WeaponModifierData");
            Type wfdModType = TypeLibrary.GetType("WeaponFiringDataModifier");
            Type dispModType = TypeLibrary.GetType("WeaponDispersionModifier");

            var modified = new List<ModEntry>();
            var zhRenames = new Dictionary<string, string>();
            var enRenames = new Dictionary<string, string>();

            foreach (CloneGatedWeaponSpec wSpec in weaponSpecs)
            {
                EbxAssetEntry entry = am.GetEbxEntry(wSpec.WeaponAsset);
                if (entry == null)
                    throw new InvalidOperationException("找不到武器资产: " + wSpec.WeaponAsset);

                EbxAsset weaponAsset = am.GetEbx(entry);
                object swd = weaponAsset.Objects.First(o => o.GetType().Name == "SoldierWeaponData");

                // Enable V-key Clone Weapon toggle on SoldierWeaponData while keeping Slot 0 100% vanilla for Bots!
                SetProp(swd, "SwitchToCloneWeaponOnInput", InputConceptFireModeV);
                SetProp(swd, "SwitchToCloneWhenOutOfAmmo", false); // Critical: Bots running empty NEVER auto-switch to Clone!
                SetProp(swd, "RedeployWhenSwitchingWeaponStates", true);
                SetProp(swd, "CopyCloneWeaponAmmo", false);        // Independent ammo pool -> instant HUD ammo jump confirms V-mode!
                SetProp(swd, "CopyCloneWeaponMags", false);

                // Grab the EXACT vanilla MP base WeaponFiringData (Slot 0 stays vanilla!)
                PointerRef baseWfPr = (PointerRef)GetProp(swd, "WeaponFiring");
                if (baseWfPr.Type != PointerRefType.Internal || baseWfPr.Internal == null)
                    throw new InvalidOperationException("武器基础 WeaponFiring 不是 Internal 对象: " + wSpec.WeaponAsset);
                object baseWfd = baseWfPr.Internal;
                SetProp(baseWfd, "AltDeployTime", 0.2f); // Snappy 0.2s toggle

                // Free the V key if vanilla weapon uses V for Single-Fire toggle (Fedorov) or Zeroing (Martini-Henry)
                if (wSpec.ClearFireLogicToggle)
                {
                    object baseFfd = ((PointerRef)GetProp(baseWfd, "PrimaryFire")).Internal;
                    object baseFl = GetProp(baseFfd, "FireLogic");
                    IList flArr = GetProp(baseFl, "FireLogicTypeArray") as IList;
                    if (flArr != null) flArr.Clear();
                }
                if (wSpec.ClearZeroingModes)
                {
                    foreach (object zm in weaponAsset.Objects.Where(o => o.GetType().Name == "WeaponZeroingModifier"))
                    {
                        SetProp(zm, "DefaultZeroingDistance", -1.0f);
                        IList modes = GetProp(zm, "Modes") as IList;
                        if (modes != null) modes.Clear();
                    }
                }

                // Grab template WeaponShotModifier if this weapon uses LaserHitscan presets (e.g. Martini-Henry Sniper Mod[6] override)
                object templateShotMod = weaponAsset.Objects.FirstOrDefault(o => o.GetType().Name == "WeaponShotModifier");

                IList weaponModList = (IList)GetProp(swd, "WeaponModifierData");
                Console.WriteLine("  [+] " + wSpec.Label);

                foreach (VariantClonePresetSpec preset in wSpec.Variants)
                {
                    // 1. Wire SoldierWeaponUnlockAsset -> AddCloneWeaponToSlot = 4 + UnlockToApplyToCloneWeapon
                    EbxAssetEntry wuEntry = am.GetEbxEntry(preset.WeaponUnlockAsset);
                    if (wuEntry == null)
                        throw new InvalidOperationException("找不到武器 UnlockAsset: " + preset.WeaponUnlockAsset);
                    EbxAsset wuAsset = am.GetEbx(wuEntry);

                    EbxAssetEntry cuEntry = am.GetEbxEntry(preset.CloneUnlockAsset);
                    if (cuEntry == null)
                        throw new InvalidOperationException("找不到克隆标记 UnlockAsset: " + preset.CloneUnlockAsset);
                    EbxAsset cuAsset = am.GetEbx(cuEntry);
                    Guid cloneUnlockExpGuid = ((AssetClassGuid)GetProp(cuAsset.RootObject, "__InstanceGuid")).ExportedGuid;
                    PointerRef cloneUnlockRef = new PointerRef(new EbxImportReference { FileGuid = cuAsset.FileGuid, ClassGuid = cloneUnlockExpGuid });

                    SetProp(wuAsset.RootObject, "AddCloneWeaponToSlot", 4);
                    SetProp(wuAsset.RootObject, "UnlockToApplyToCloneWeapon", cloneUnlockRef);
                    modified.Add(new ModEntry { AssetName = preset.WeaponUnlockAsset, Asset = wuAsset });

                    // 2. Clone vanilla WeaponFiringData exclusively for this variant's V-key Clone Mode!
                    object clonedWfd = CloneEbxObjectIntoAsset(baseWfd, weaponAsset, exportObject: false);
                    SetProp(clonedWfd, "AltDeployTime", 0.2f);
                    SetProp(clonedWfd, "AltDeployId", -1);
                    PointerRef pfPr = (PointerRef)GetProp(clonedWfd, "PrimaryFire");
                    if (pfPr.Type != PointerRefType.Internal || pfPr.Internal == null)
                        throw new InvalidOperationException("克隆后的 WeaponFiringData 缺少 PrimaryFire: " + preset.WeaponUnlockAsset);
                    object ffd = pfPr.Internal;

                    // Configure Ammo & OverHeat
                    object ammo = GetProp(ffd, "Ammo");
                    if (preset.KeepBoltReload)
                    {
                        SetProp(ammo, "NumberOfMagazines", preset.NumMagazines);
                    }
                    else
                    {
                        SetProp(ammo, "MagazineCapacity", preset.MagCapacity);
                        SetProp(ammo, "NumberOfMagazines", preset.NumMagazines);
                        SetProp(ammo, "AutoReplenishMagazine", true);
                        SetProp(ammo, "AutoReplenishDelay", 1.0f);
                    }

                    if (preset.ZeroOverheat)
                    {
                        object overheat = GetProp(ffd, "OverHeat");
                        SetProp(overheat, "HeatPerBullet", 0.0f);
                    }

                    object shot = GetProp(ffd, "Shot");

                    if (preset.HasExplosion || preset.LaserHitscan || preset.HasVehicleDetonation)
                    {
                        PointerRef origPd = (PointerRef)GetProp(shot, "ProjectileData");
                        if (origPd.Type != PointerRefType.External || !bulletByGuid.ContainsKey(origPd.External.FileGuid))
                            throw new InvalidOperationException("无法定位武器原始子弹: " + wSpec.WeaponAsset + " -> " + preset.WeaponUnlockAsset);

                        EbxAsset origBulletAsset = am.GetEbx(bulletByGuid[origPd.External.FileGuid]);
                        object origBullet = origBulletAsset.Objects.First(o => o.GetType().Name == "BulletEntityData");
                        object clonedBullet = CloneEbxObjectIntoAsset(origBullet, weaponAsset, exportObject: true);

                        if (preset.HasExplosion)
                        {
                            object explosion = CreateExplosiveEntity(weaponAsset, preset);
                            SetProp(clonedBullet, "Explosion", new PointerRef(explosion));
                            SetProp(clonedBullet, "TimeToArmExplosion", 0.0f);

                            Type hitReactType = GetPropInfo(clonedBullet.GetType(), "HitReactionWeaponType").PropertyType;
                            SetProp(clonedBullet, "HitReactionWeaponType", Enum.Parse(hitReactType, "AntHitReactionWeaponType_Explosion"));
                        }

                        if (preset.BulletMaterialPacked != 0u)
                        {
                            object bMat = GetProp(clonedBullet, "MaterialPair");
                            SetProp(bMat, "Packed", preset.BulletMaterialPacked);
                            SetProp(clonedBullet, "MaterialPair", bMat);
                        }

                        if (preset.DirectDamageOverride > 0.0f)
                        {
                            SetProp(clonedBullet, "StartDamage", preset.DirectDamageOverride);
                            SetProp(clonedBullet, "EndDamage", preset.DirectDamageOverride);
                            PointerRef curveRef = (PointerRef)GetProp(clonedBullet, "DamageCurve");
                            if (curveRef.Type == PointerRefType.Internal && curveRef.Internal != null)
                            {
                                IList pts = GetProp(curveRef.Internal, "Points") as IList;
                                if (pts != null)
                                {
                                    for (int pi = 0; pi < pts.Count; pi++)
                                    {
                                        object pt = pts[pi];
                                        SetProp(pt, "Y", preset.DirectDamageOverride);
                                        SetProp(pt, "K", 0.0f);
                                        pts[pi] = pt;
                                    }
                                }
                            }
                        }

                        if (preset.ImpactImpulseOverride > 0.0f)
                        {
                            SetProp(clonedBullet, "ImpactImpulse", preset.ImpactImpulseOverride);
                        }

                        if (preset.HasVehicleDetonation)
                        {
                            SetProp(clonedBullet, "HasVehicleDetonation", true);
                            SetProp(clonedBullet, "VehicleDetonationRadius", preset.VehicleDetonationRadius);
                            SetProp(clonedBullet, "VehicleDetonationActivationDelay", preset.VehicleDetonationActivationDelay);
                            SetProp(clonedBullet, "VehicleDetonationUsesFriendlyFireRules", true);
                            SetProp(clonedBullet, "DetonateOnTimeout", preset.DetonateOnTimeout);
                            if (preset.TimeToLiveOverride > 0.0f)
                                SetProp(clonedBullet, "TimeToLive", preset.TimeToLiveOverride);
                        }

                        if (preset.LaserHitscan)
                        {
                            SetProp(clonedBullet, "Gravity", 0.0f);
                            SetProp(clonedBullet, "Drag", 0.0f);
                            SetProp(clonedBullet, "InitialSpeed", preset.HitscanSpeed);
                            if (preset.TimeToLiveOverride <= 0.0f)
                                SetProp(clonedBullet, "TimeToLive", 2.0f);
                            SetProp(clonedBullet, "VisualConvergeDistance", 5.0f);
                            SetProp(clonedBullet, "VisualConvergenceDelay", 0.0f);
                            SetProp(clonedBullet, "VisualConvergenceDuration", 0.01f);

                            SetVec3Prop(shot, "InitialSpeed", 0.0f, 0.0f, preset.HitscanSpeed);
                            SetVec3Prop(shot, "InitialDirection", 0.0f, 0.0f, 1.0f);
                            SetVec3Prop(shot, "CameraSpawnOffset", 0.0f, 0.0f, 0.0f);
                            SetProp(shot, "ForceSpawnToCamera", true);
                            SetProp(shot, "ActiveForceSpawnToCamera", true);

                            object wdisp = GetProp(ffd, "WeaponDispersion");
                            foreach (string dname in new[] { "StandDispersion", "CrouchDispersion", "ProneDispersion" })
                            {
                                object sub = GetProp(wdisp, dname);
                                SetProp(sub, "MinAngle", 0.0f);
                                SetProp(sub, "MaxAngle", 0.0f);
                                SetProp(sub, "IncreasePerShot", 0.0f);
                                SetProp(wdisp, dname, sub);
                            }
                            SetProp(wdisp, "JumpDispersionAngle", 0.0f);
                            SetProp(wdisp, "ProneTransitionDispersionAngle", 0.0f);
                            SetProp(wdisp, "MoveDispersionAngle", 0.0f);
                            SetProp(wdisp, "MoveZoomedDispersionAngle", 0.0f);
                            SetProp(ffd, "WeaponDispersion", wdisp);
                        }

                        SetProp(shot, "ProjectileData", new PointerRef(clonedBullet));
                        SetProp(ffd, "Shot", shot);
                    }

                    // 3. Append a new WeaponModifierData keyed to cloneUnlockExpGuid at the END of WeaponModifierData!
                    object cloneWmd = Activator.CreateInstance(wmdType);
                    SetProp(cloneWmd, "UnlockAssetGuid", cloneUnlockExpGuid);
                    IList cloneModList = (IList)GetProp(cloneWmd, "Modifiers");

                    object wfdMod = Activator.CreateInstance(wfdModType);
                    AssignGuid(wfdMod, weaponAsset, exportObject: false);
                    SetProp(wfdMod, "ApplyOrder", -1);
                    SetProp(wfdMod, "WeaponFiring", new PointerRef(clonedWfd));
                    weaponAsset.AddObject(wfdMod);
                    cloneModList.Add(new PointerRef(wfdMod));

                    if (preset.LaserHitscan)
                    {
                        if (templateShotMod != null)
                        {
                            object cloneShotMod = CloneEbxObjectIntoAsset(templateShotMod, weaponAsset, exportObject: false);
                            SetProp(cloneShotMod, "ApplyOrder", -1);
                            SetVec3Prop(cloneShotMod, "InitialSpeed", 0.0f, 0.0f, preset.HitscanSpeed);
                            SetVec3Prop(cloneShotMod, "InitialDirection", 0.0f, 0.0f, 1.0f);
                            SetVec3Prop(cloneShotMod, "InitialPosition", 0.0f, 0.0f, 0.0f);
                            SetVec3Prop(cloneShotMod, "CameraSpawnOffset", 0.0f, 0.0f, 0.0f);
                            SetProp(cloneShotMod, "NumberOfBulletsPerShell", -1);
                            cloneModList.Add(new PointerRef(cloneShotMod));
                        }
                        object cloneDispMod = Activator.CreateInstance(dispModType);
                        AssignGuid(cloneDispMod, weaponAsset, exportObject: false);
                        SetProp(cloneDispMod, "ApplyOrder", -1);
                        SetProp(cloneDispMod, "HorizontalModifier", 0.0f);
                        SetProp(cloneDispMod, "VerticalModifier", 0.0f);
                        weaponAsset.AddObject(cloneDispMod);
                        cloneModList.Add(new PointerRef(cloneDispMod));
                    }

                    weaponModList.Add(cloneWmd);

                    zhRenames[preset.WeaponNameSid] = preset.DisplayNameZh;
                    enRenames[preset.WeaponNameSid] = preset.DisplayNameEn;
                    Console.WriteLine("      * 变体 " + Path.GetFileName(preset.WeaponUnlockAsset) + " (Slot 4 Clone) -> " + preset.DisplayNameZh + " / " + preset.DisplayNameEn);
                }

                modified.Add(new ModEntry { AssetName = wSpec.WeaponAsset, Asset = weaponAsset });
            }

            // Restore Martini-Henry near-solid tight hipfire crosshair & zero spread across all stances (Stand/Crouch/Prone/Moving/Jumping/Suppression)
            {
                string swayName = "gameplay/weapons/singleaction/martinihenry/martinihenry_gunsway";
                EbxAsset swayAsset = am.GetEbx(am.GetEbxEntry(swayName));
                ZeroGunSwayDispersion(swayAsset);
                modified.Add(new ModEntry { AssetName = swayName, Asset = swayAsset });
                Console.WriteLine("  [+] " + swayName + ": 全姿态散布归零（恢复腰射近实心十字准星，指哪打哪）");
            }

            // Customize fx/weapons/grenades/fx_grenade_at_light into a Smokeless AT Grenade Fireball (keeps orange flash + 0.2s Anim_FireBall_8x4 + sparks + debris + AT boom, removes both 1.0s & 1.5s smoke clouds!)
            {
                string fxCleanName = "fx/weapons/grenades/fx_grenade_at_light";
                EbxAsset fxAsset = am.GetEbx(am.GetEbxEntry(fxCleanName));
                object eed = fxAsset.Objects.First(o => o.GetType().Name == "EffectEntityData");
                SetQualityScalable(eed, "MaxActiveInstanceCount", 120);
                IList comps = (IList)GetProp(eed, "Components");
                int removedSmoke = 0;
                int swappedFireball = 0;
                for (int ci = comps.Count - 1; ci >= 0; ci--)
                {
                    PointerRef pr = (PointerRef)comps[ci];
                    if (pr.Type != PointerRefType.Internal || pr.Internal == null) continue;
                    string ctn = pr.Internal.GetType().Name;
                    if (ctn == "EmitterEntityData" || ctn == "LightEffectEntityData" || ctn == "SoundEffectEntityData")
                        SetQualityScalable(pr.Internal, "MaxActiveInstanceCount", 120);
                    if (ctn != "EmitterEntityData") continue;
                    PointerRef emPr = (PointerRef)GetProp(pr.Internal, "Emitter");
                    if (emPr.Type != PointerRefType.External) continue;
                    EbxAssetEntry emEntry = am.GetEbxEntry(emPr.External.FileGuid);
                    if (emEntry == null) continue;
                    string emName = emEntry.Name.ToLowerInvariant();
                    if (emName.Contains("em_grenade_frag_smoke"))
                    {
                        comps.RemoveAt(ci);
                        removedSmoke++;
                    }
                    else if (emName.Contains("em_atgrenade_smokeexp_pyro"))
                    {
                        // Replace 1.5s Anim_SmokeLoop_Thin_8x48 lingering smoke emitter with 0.2s Anim_FireBall_8x4 pure AT fireball!
                        SetProp(pr.Internal, "Emitter", new PointerRef(new EbxImportReference
                        {
                            FileGuid = EmAtFireballFile,
                            ClassGuid = EmAtFireballClass
                        }));
                        swappedFireball++;
                    }
                }
                if (removedSmoke != 1 || swappedFireball != 1)
                    throw new InvalidOperationException("FX_Grenade_AT_Light 去烟尘改造异常: removedSmoke=" + removedSmoke + ", swappedFireball=" + swappedFireball);
                modified.Add(new ModEntry { AssetName = fxCleanName, Asset = fxAsset });
                Console.WriteLine("  [+] " + fxCleanName + ": 无烟尘纯净反坦克手雷爆炸特效（保留火球/闪光/火花/碎屑/音效，并发上限升至120防高速连发吞特效，剔除全部滞留烟尘）");
            }

            // Customize fx/destruction/gameplay/fx_runner_flare_destruction into a Smokeless AT-Grenade Fireball + Double Huge Flying Sparks
            // (AT Grenade's exact 0.2s Anim_FireBall_8x4 pure fireball + em_atgrenade_sparks + em_atgrenade_sparks_02 + 50 metal sparks + bright orange PointLight + AT Grenade boom; ZERO smoke!)
            {
                string fxSparkName = "fx/destruction/gameplay/fx_runner_flare_destruction";
                EbxAsset fxAsset = am.GetEbx(am.GetEbxEntry(fxSparkName));
                object sparkEed = fxAsset.Objects.First(o => o.GetType().Name == "EffectEntityData");
                SetQualityScalable(sparkEed, "CullDistance", 500.0f);
                int swappedSmoke = 0;
                int swappedFireball = 0;
                int swappedSparks2 = 0;
                int swappedMetal = 0;
                int swappedSound = 0;
                int tunedLight = 0;

                foreach (object obj in fxAsset.Objects)
                {
                    string tn = obj.GetType().Name;
                    if (tn == "EmitterEntityData")
                    {
                        PointerRef emPr = (PointerRef)GetProp(obj, "Emitter");
                        if (emPr.Type != PointerRefType.External) continue;
                        EbxAssetEntry emEntry = am.GetEbxEntry(emPr.External.FileGuid);
                        if (emEntry == null) continue;
                        string emName = emEntry.Name.ToLowerInvariant();
                        if (emName.Contains("smokethick"))
                        {
                            SetProp(obj, "Emitter", new PointerRef(new EbxImportReference
                            {
                                FileGuid = EmAtSparks1File,
                                ClassGuid = EmAtSparks1Class
                            }));
                            SetQualityScalable(obj, "Enable", true);
                            swappedSmoke++;
                        }
                        else if (emName.Contains("destruction_explosion"))
                        {
                            SetProp(obj, "Emitter", new PointerRef(new EbxImportReference
                            {
                                FileGuid = EmAtFireballFile,
                                ClassGuid = EmAtFireballClass
                            }));
                            // CRITICAL: vanilla destruction_explosion emitter has Enable=L/M/H/U=False! Force Enable=True so the 0.2s AT fireball renders!
                            SetQualityScalable(obj, "Enable", true);
                            swappedFireball++;
                        }
                        else if (emName.Contains("destruction_ws_sparks"))
                        {
                            SetProp(obj, "Emitter", new PointerRef(new EbxImportReference
                            {
                                FileGuid = EmAtSparks2File,
                                ClassGuid = EmAtSparks2Class
                            }));
                            SetQualityScalable(obj, "Enable", true);
                            swappedSparks2++;
                        }
                        else if (emName.Contains("destruction_metaldebris"))
                        {
                            SetProp(obj, "Emitter", new PointerRef(new EbxImportReference
                            {
                                FileGuid = EmMetalSparksFile,
                                ClassGuid = EmMetalSparksClass
                            }));
                            SetQualityScalable(obj, "Enable", true);
                            swappedMetal++;
                        }
                    }
                    else if (tn == "SoundEffectEntityData")
                    {
                        SetProp(obj, "Sound", new PointerRef(new EbxImportReference
                        {
                            FileGuid = SndExpAtFile,
                            ClassGuid = SndExpAtClass
                        }));
                        SetQualityScalable(obj, "Enable", true);
                        swappedSound++;
                    }
                    else if (tn == "LightEffectEntityData")
                    {
                        SetProp(obj, "Lifetime", 0.15f);
                        SetQualityScalable(obj, "Enable", true);
                        tunedLight++;
                    }
                    else if (tn == "PointLightEntityData")
                    {
                        SetProp(obj, "Intensity", 8000.0f);
                        SetProp(obj, "Radius", 12.0f);
                        tunedLight++;
                    }
                }
                if (swappedSmoke != 1 || swappedFireball != 1 || swappedSparks2 != 1 || swappedMetal != 1 || swappedSound != 1 || tunedLight < 2)
                    throw new InvalidOperationException("FX_Runner_Flare_Destruction 反坦火球+巨型火花改造异常: smoke=" + swappedSmoke + ", fireball=" + swappedFireball + ", sparks2=" + swappedSparks2 + ", metal=" + swappedMetal + ", sound=" + swappedSound + ", light=" + tunedLight);

                modified.Add(new ModEntry { AssetName = fxSparkName, Asset = fxAsset });
                Console.WriteLine("  [+] " + fxSparkName + ": 反坦克手雷纯净火球+双层巨型飞溅火花特效（强制Enable=True启用0.2s反坦火球 + AT巨型火花1+2 + 50颗金属火花 + 8000强点光 + 反坦音效，Cull=500m，零烟尘）");
            }

            // Customize fx/destruction/gameplay/fx_ammopouch_destruction into Genuine Smokeless Rapid-Fire Explosion
            // (2m HDR 360-deg tripmine flames + 0.2s AT fireball core + 5m huge AT sparks + 61 glowing hot explosion shrapnel + warm orange PointLight + Explosion_Mini; NO flat muzzleflash sprite, ZERO black smoke!)
            {
                string fxLightName = "fx/destruction/gameplay/fx_ammopouch_destruction";
                EbxAsset fxAsset = am.GetEbx(am.GetEbxEntry(fxLightName));
                object eed = fxAsset.Objects.First(o => o.GetType().Name == "EffectEntityData");
                SetQualityScalable(eed, "CullDistance", 350.0f);
                SetQualityScalable(eed, "MaxActiveInstanceCount", 120);
                SetQualityScalable(eed, "Enable", true);

                int swappedFlames = 0;
                int swappedFireball = 0;
                int swappedSparks = 0;
                int swappedDebris = 0;
                int tunedLight = 0;
                foreach (object obj in fxAsset.Objects)
                {
                    string tn = obj.GetType().Name;
                    if (tn == "EmitterEntityData")
                    {
                        SetQualityScalable(obj, "MaxActiveInstanceCount", 120);
                        SetQualityScalable(obj, "Enable", true);
                        PointerRef emPr = (PointerRef)GetProp(obj, "Emitter");
                        if (emPr.Type != PointerRefType.External) continue;
                        EbxAssetEntry emEntry = am.GetEbxEntry(emPr.External.FileGuid);
                        if (emEntry == null) continue;
                        string emName = emEntry.Name.ToLowerInvariant();
                        if (emName.Contains("smokethick"))
                        {
                            SetProp(obj, "Emitter", new PointerRef(new EbxImportReference { FileGuid = EmTripFlamesFile, ClassGuid = EmTripFlamesClass }));
                            swappedFlames++;
                        }
                        else if (emName.Contains("destruction_explosion"))
                        {
                            // Replace disabled vanilla explosion slot with 0.2s dense AT fireball core (NOT flat MuzzleFlash_3p sprite!)
                            SetProp(obj, "Emitter", new PointerRef(new EbxImportReference { FileGuid = EmAtFireballFile, ClassGuid = EmAtFireballClass }));
                            swappedFireball++;
                        }
                        else if (emName.Contains("destruction_ws_sparks"))
                        {
                            SetProp(obj, "Emitter", new PointerRef(new EbxImportReference { FileGuid = EmAtSparks1File, ClassGuid = EmAtSparks1Class }));
                            swappedSparks++;
                        }
                        else if (emName.Contains("metaldebris"))
                        {
                            SetProp(obj, "Emitter", new PointerRef(new EbxImportReference { FileGuid = EmAtDebrisFile, ClassGuid = EmAtDebrisClass }));
                            swappedDebris++;
                        }
                    }
                    else if (tn == "SoundEffectEntityData")
                    {
                        SetQualityScalable(obj, "MaxActiveInstanceCount", 120);
                        SetQualityScalable(obj, "Enable", true);
                    }
                    else if (tn == "LightEffectEntityData")
                    {
                        SetProp(obj, "Lifetime", 0.2f);
                        SetQualityScalable(obj, "MaxActiveInstanceCount", 120);
                        SetQualityScalable(obj, "Enable", true);
                        tunedLight++;
                    }
                    else if (tn == "PointLightEntityData")
                    {
                        SetProp(obj, "Intensity", 6000.0f);
                        SetProp(obj, "Radius", 10.0f);
                        tunedLight++;
                    }
                }
                if (swappedFlames != 1 || swappedFireball != 1 || swappedSparks != 1 || swappedDebris != 1 || tunedLight < 2)
                    throw new InvalidOperationException("FX_AmmoPouch_Destruction 真无烟爆炸改造异常: flames=" + swappedFlames + ", fireball=" + swappedFireball + ", sparks=" + swappedSparks + ", debris=" + swappedDebris + ", light=" + tunedLight);

                modified.Add(new ModEntry { AssetName = fxLightName, Asset = fxAsset });
                Console.WriteLine("  [+] " + fxLightName + ": 连发轻爆真无烟爆炸特效（2m 360°爆燃焰浪 + 0.2s反坦火球核心 + 5m巨型爆炸火花 + 61炽热弹片 + 6000强点光 + Explosion_Mini，全并发120，剔除枪口火贴图与全部黑烟）");
            }

            // Customize fx/destruction/gameplay/fx_bandages_destruction into Genuine Smokeless High-Visibility AA Flak Airburst
            // (2m HDR 360-deg sky burst flames + 0.2s AT fireball core + 5m huge sky sparks + 8m shockwave distortion ring + AA_Flak boom; NO dark smudges, ZERO black smoke!)
            {
                string fxAaName = "fx/destruction/gameplay/fx_bandages_destruction";
                EbxAsset fxAsset = am.GetEbx(am.GetEbxEntry(fxAaName));
                object eed = fxAsset.Objects.First(o => o.GetType().Name == "EffectEntityData");
                SetQualityScalable(eed, "CullDistance", 750.0f);
                SetQualityScalable(eed, "MaxActiveInstanceCount", 180);
                SetQualityScalable(eed, "Enable", true);

                int swappedFlames = 0;
                int swappedFireball = 0;
                int swappedSparks = 0;
                int swappedShock = 0;
                int swappedSound = 0;
                int tunedLight = 0;
                foreach (object obj in fxAsset.Objects)
                {
                    string tn = obj.GetType().Name;
                    if (tn == "EmitterEntityData")
                    {
                        SetQualityScalable(obj, "MaxActiveInstanceCount", 180);
                        SetQualityScalable(obj, "Enable", true);
                        PointerRef emPr = (PointerRef)GetProp(obj, "Emitter");
                        if (emPr.Type != PointerRefType.External) continue;
                        EbxAssetEntry emEntry = am.GetEbxEntry(emPr.External.FileGuid);
                        if (emEntry == null) continue;
                        string emName = emEntry.Name.ToLowerInvariant();
                        if (emName.Contains("smokethick"))
                        {
                            SetProp(obj, "Emitter", new PointerRef(new EbxImportReference { FileGuid = EmTripFlamesFile, ClassGuid = EmTripFlamesClass }));
                            swappedFlames++;
                        }
                        else if (emName.Contains("canvas"))
                        {
                            SetProp(obj, "Emitter", new PointerRef(new EbxImportReference { FileGuid = EmAtSparks1File, ClassGuid = EmAtSparks1Class }));
                            swappedSparks++;
                        }
                        else if (emName.Contains("splinter"))
                        {
                            SetProp(obj, "Emitter", new PointerRef(new EbxImportReference { FileGuid = EmTripShockFile, ClassGuid = EmTripShockClass }));
                            swappedShock++;
                        }
                        else if (emName.Contains("destruction_explosion"))
                        {
                            SetProp(obj, "Emitter", new PointerRef(new EbxImportReference { FileGuid = EmAtFireballFile, ClassGuid = EmAtFireballClass }));
                            swappedFireball++;
                        }
                    }
                    else if (tn == "SoundEffectEntityData")
                    {
                        SetProp(obj, "Sound", new PointerRef(new EbxImportReference { FileGuid = SndExpAaFlakFile, ClassGuid = SndExpAaFlakClass }));
                        SetQualityScalable(obj, "MaxActiveInstanceCount", 180);
                        SetQualityScalable(obj, "Enable", true);
                        swappedSound++;
                    }
                    else if (tn == "LightEffectEntityData")
                    {
                        SetProp(obj, "Lifetime", 0.2f);
                        SetQualityScalable(obj, "MaxActiveInstanceCount", 180);
                        SetQualityScalable(obj, "Enable", true);
                        tunedLight++;
                    }
                    else if (tn == "PointLightEntityData")
                    {
                        SetProp(obj, "Intensity", 6000.0f);
                        SetProp(obj, "Radius", 14.0f);
                        tunedLight++;
                    }
                }
                if (swappedFlames != 1 || swappedFireball != 1 || swappedSparks != 1 || swappedShock != 1 || swappedSound != 1 || tunedLight < 2)
                    throw new InvalidOperationException("FX_Bandages_Destruction 真无烟防空高射改造异常: flames=" + swappedFlames + ", fb=" + swappedFireball + ", spk=" + swappedSparks + ", shk=" + swappedShock + ", snd=" + swappedSound + ", lgt=" + tunedLight);

                modified.Add(new ModEntry { AssetName = fxAaName, Asset = fxAsset });
                Console.WriteLine("  [+] " + fxAaName + ": 连发无黑烟防空高射真爆炸特效（2m高空爆燃焰浪 + 0.2s反坦火球核心 + 5m巨型火花 + 8m冲击波纹 + AA_Flak音效，全并发180/Cull=750m，零黑烟零暗块）");
            }

            // Build FsLocalizationPlugin delta patches for both Traditional Chinese (fs_zh_loc) and English (fs_us_loc)
            Assembly fsLocAsm = Assembly.LoadFrom(Path.Combine(frostyDir, "Plugins", "FsLocalizationPlugin.dll"));
            var customEntries = new List<CustomModEntry>
            {
                BuildLocPatchEntry(am, fsLocAsm, "Localization/fs_zh_loc", zhRenames),
                BuildLocPatchEntry(am, fsLocAsm, "Localization/fs_us_loc", enRenames)
            };
            Console.WriteLine("  [+] 武器变体改名本地化差异包: fs_zh_loc (" + zhRenames.Count + " 词条) + fs_us_loc (" + enRenames.Count + " 词条)");

            WriteFbmod(
                outPath,
                gameHead,
                "4-Class V-Key Clone Arsenal (Bot-Safe + Zero-Crater Smokeless Anti-Vehicle Auto + Martini v2.5)",
                "NieRMHY",
                "Gameplay",
                "2.8",
                "Press V in-game (native CloneWeapon Slot 4) to toggle between 100% Vanilla (Slot 0, Bot-safe) and Super Mod Mode (Slot 4). Light HE (SMG 08/18 Factory, Fedorov Trench, M1917 Low Weight) & M1917 AA Flak use Row 53 zero-demo trigger + Row 151 K-Bullet AP explosion (full anti-vehicle on tanks/cars/planes with ZERO wall/cover/terrain destruction) and genuine smokeless explosion FX (2m HDR 360-deg tripmine flames + 0.2s AT fireball + 5m AT sparks + glowing shrapnel/8m shockwave, NO muzzleflash sprite, MaxActive=120/180 on all children). Optical Heavy Demo variants keep 2.5x wall demo with zero terrain cratering and smokeless AT fireball (MaxActive=120).",
                "https://github.com/NieRMHY/BF1-MODS",
                modified,
                customEntries);

            return customEntries;
        }

        private static void BuildVehiclesUnlimitedMod(AssetManager am, uint gameHead, string outPath)
        {
            Console.WriteLine("\n=== 构建 Mod 3: BF1-Vehicles-Unlimited-NoCD.fbmod ===");
            var modified = new List<ModEntry>();
            var addedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. All MP Vehicle / Behemoth / Stationary / Vehicle Equipment WeaponFiringDataAssets:
            //    Infinite mag (999 or -1), infinite reserve (-1), zero overheat, ultra-fast reload & ability CD
            int weaponCount = 0;
            int equipCount = 0;
            foreach (EbxAssetEntry e in am.EnumerateEbx())
            {
                string n = e.Name;
                bool isVehOrStat =
                    n.IndexOf("gameplay/vehicles/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("stationary", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isVehOrStat) continue;
                bool isFiringCand =
                    n.IndexOf("weapondata", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("equipmentdata", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("firing", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isFiringCand) continue;
                if (n.IndexOf("_sp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("/sp/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("_ai", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("selfdestruct", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("dummy", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("uidata", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                EbxAsset asset;
                try { asset = am.GetEbx(e); } catch { continue; }
                if (asset == null) continue;
                var ffds = asset.Objects.Where(o => o.GetType().Name == "FiringFunctionData").ToList();
                if (ffds.Count == 0) continue;

                bool isEquip = n.IndexOf("equipmentdata", StringComparison.OrdinalIgnoreCase) >= 0;
                float reloadCap = isEquip ? 0.5f : 0.15f;
                float repDelay = isEquip ? 0.5f : 0.15f;

                foreach (object ffd in ffds)
                {
                    object ammo = GetProp(ffd, "Ammo");
                    if (ammo != null)
                    {
                        int magCap = Convert.ToInt32(GetProp(ammo, "MagazineCapacity"));
                        if (magCap > 0)
                            SetProp(ammo, "MagazineCapacity", 999);
                        SetProp(ammo, "NumberOfMagazines", -1);
                        SetProp(ammo, "AutoReplenishMagazine", true);
                        SetProp(ammo, "AutoReplenishWhenInactive", true);
                        SetProp(ammo, "AutoReplenishDelay", repDelay);
                    }

                    object overheat = GetProp(ffd, "OverHeat");
                    if (overheat != null)
                    {
                        SetProp(overheat, "HeatPerBullet", 0.0f);
                        SetProp(overheat, "HeatDropPerSecond", 100.0f);
                        SetProp(overheat, "OverHeatDropDelay", 0.0f);
                        SetProp(overheat, "OverHeatPenaltyTime", 0.0f);
                    }

                    object fl = GetProp(ffd, "FireLogic");
                    if (fl != null)
                    {
                        object bolt = GetProp(fl, "BoltAction");
                        if (bolt != null)
                        {
                            float bt = Convert.ToSingle(GetProp(bolt, "BoltActionTime"));
                            if (bt > 0.15f)
                                SetProp(bolt, "BoltActionTime", 0.15f);
                        }

                        IEnumerable ria = GetProp(fl, "ReloadInfoArray") as IEnumerable;
                        if (ria != null)
                        {
                            foreach (object ri in ria)
                            {
                                float rt = Convert.ToSingle(GetProp(ri, "ReloadTime"));
                                if (rt > reloadCap) SetProp(ri, "ReloadTime", reloadCap);
                                float rtbl = Convert.ToSingle(GetProp(ri, "ReloadTimeBulletsLeft"));
                                if (rtbl > reloadCap) SetProp(ri, "ReloadTimeBulletsLeft", reloadCap);
                                SetProp(ri, "ReloadDelay", 0.0f);
                                SetProp(ri, "PostReloadDelay", 0.0f);
                                SetProp(ri, "BridgeDelay", 0.0f);
                            }
                        }
                    }
                }

                foreach (object wfd in asset.Objects.Where(o => o.GetType().Name == "WeaponFiringData"))
                {
                    SetProp(wfd, "ReactivateCooldownTime", 0.0f);
                }

                if (addedNames.Add(n))
                {
                    modified.Add(new ModEntry { AssetName = n, Asset = asset });
                    if (isEquip) equipCount++; else weaponCount++;
                }
            }
            Console.WriteLine("  [+] 全载具/巨兽/固定武器无限弹药零过热无CD: " + weaponCount + " 武器 + " + equipCount + " 载具技能配备");

            // 2. Normal deployable vehicle spawners (NOT Trains/Zeppelins/Dreadnoughts/Char 2C):
            //    Remove team simultaneous vehicle cap, increase per-spawner simultaneous count to 3, and drop respawn delay to 3s
            Guid baseSpawnerGuid = new Guid("8178bf6e-b7bb-11e2-b164-ec11ce0cac5e"); // gameplay/vehiclespawnerprefabs/spawnerprefab
            int hashVal = Utils.HashString("Value");
            int hashMaxSim = Utils.HashString("MaxCountSimultaneously");
            int hashSpawnDelay = Utils.HashString("SpawnDelay");
            int hashTotAll = Utils.HashString("TotalCountSimultaneouslyOfType");
            int hashTotT1 = Utils.HashString("TotalCountSimultaneouslyOfTypeTeam1");
            int hashTotT2 = Utils.HashString("TotalCountSimultaneouslyOfTypeTeam2");

            string[] normalSpawners = new[]
            {
                "gameplay/vehiclespawnerprefabs/spawnerprefab_tanker",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_tanker_markv",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_tanker_putilov",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_tanker_wheeled",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_pilot_base",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_pilot_fightersonly",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_pilot_nobombers",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_pilot_noheavybomber",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_cavalryman",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_cavalryman_gasmask",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_armoredcar",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_transportcar",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_sidecarmotorcycle",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_torpedoboat",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_torpedoboat_nonsurroundingarea",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_coastalairship",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_destroyer_surrounding",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_y_lighter",
                "gameplay/vehiclespawnerprefabs/spawnerprefab_y_lighter_allowedinsurrounding"
            };

            Type intEntType = TypeLibrary.GetType("IntEntityData");
            Type fltEntType = TypeLibrary.GetType("FloatEntityData");
            Type pcType = TypeLibrary.GetType("PropertyConnection");
            Type realmType = GetPropInfo(intEntType, "Realm").PropertyType;
            object realmClientAndServer = Enum.Parse(realmType, "Realm_ClientAndServer");

            int spawnerModCount = 0;
            foreach (string spName in normalSpawners)
            {
                EbxAssetEntry entry = am.GetEbxEntry(spName);
                if (entry == null) continue;
                EbxAsset asset = am.GetEbx(entry);
                if (asset == null) continue;

                // Clear team-level simultaneous vehicle caps on SelectionMappingEntityData
                foreach (object sm in asset.Objects.Where(o => o.GetType().Name == "SelectionMappingEntityData"))
                {
                    SetProp(sm, "TotalCountSimultaneouslyOfSpawnType", -1);
                    SetProp(sm, "TotalCountSimultaneouslyOfSpawnTypeTeam1", -1);
                    SetProp(sm, "TotalCountSimultaneouslyOfSpawnTypeTeam2", -1);
                }

                // Remove map-level property connections that re-impose team caps or slow 90s SpawnDelay
                IList pconns = GetProp(asset.RootObject, "PropertyConnections") as IList;
                object baseSpawnerRef = asset.Objects.FirstOrDefault(o =>
                    o.GetType().Name == "SpatialPrefabReferenceObjectData" &&
                    ((PointerRef)GetProp(o, "Blueprint")).Type == PointerRefType.External &&
                    ((PointerRef)GetProp(o, "Blueprint")).External.FileGuid == baseSpawnerGuid);

                if (pconns != null)
                {
                    for (int i = pconns.Count - 1; i >= 0; i--)
                    {
                        object pc = pconns[i];
                        int srcId = Convert.ToInt32(GetProp(pc, "SourceFieldId"));
                        int tgtId = Convert.ToInt32(GetProp(pc, "TargetFieldId"));
                        PointerRef tgtPr = (PointerRef)GetProp(pc, "Target");
                        bool isCapOverride = (srcId == hashTotAll || srcId == hashTotT1 || srcId == hashTotT2);
                        bool isDelayOverride = (baseSpawnerRef != null && ReferenceEquals(tgtPr.Internal, baseSpawnerRef) &&
                                                (tgtId == hashSpawnDelay || tgtId == hashMaxSim));
                        if (isCapOverride || isDelayOverride)
                            pconns.RemoveAt(i);
                    }
                }

                // Wire constant MaxCountSimultaneously = 3 & SpawnDelay = 3.0f into the base spawnerprefab
                if (baseSpawnerRef != null && pconns != null)
                {
                    IList rootObjs = GetProp(asset.RootObject, "Objects") as IList;

                    object maxSimEnt = Activator.CreateInstance(intEntType);
                    AssignGuid(maxSimEnt, asset, exportObject: false);
                    SetProp(maxSimEnt, "Realm", realmClientAndServer);
                    SetProp(maxSimEnt, "DefaultValue", 3);
                    asset.AddObject(maxSimEnt);
                    if (rootObjs != null) rootObjs.Add(new PointerRef(maxSimEnt));

                    object pcMax = Activator.CreateInstance(pcType);
                    SetProp(pcMax, "Source", new PointerRef(maxSimEnt));
                    SetProp(pcMax, "Target", new PointerRef(baseSpawnerRef));
                    SetProp(pcMax, "SourceFieldId", hashVal);
                    SetProp(pcMax, "TargetFieldId", hashMaxSim);
                    SetProp(pcMax, "Flags", (uint)19); // 0x10 TargetIsInterface | 0x03 Realm_ClientAndServer
                    pconns.Add(pcMax);

                    object delayEnt = Activator.CreateInstance(fltEntType);
                    AssignGuid(delayEnt, asset, exportObject: false);
                    SetProp(delayEnt, "Realm", realmClientAndServer);
                    SetProp(delayEnt, "DefaultValue", 3.0f);
                    asset.AddObject(delayEnt);
                    if (rootObjs != null) rootObjs.Add(new PointerRef(delayEnt));

                    object pcDelay = Activator.CreateInstance(pcType);
                    SetProp(pcDelay, "Source", new PointerRef(delayEnt));
                    SetProp(pcDelay, "Target", new PointerRef(baseSpawnerRef));
                    SetProp(pcDelay, "SourceFieldId", hashVal);
                    SetProp(pcDelay, "TargetFieldId", hashSpawnDelay);
                    SetProp(pcDelay, "Flags", (uint)19); // 0x10 TargetIsInterface | 0x03 Realm_ClientAndServer
                    pconns.Add(pcDelay);
                }

                if (addedNames.Add(spName))
                {
                    modified.Add(new ModEntry { AssetName = spName, Asset = asset });
                    spawnerModCount++;
                }
            }
            Console.WriteLine("  [+] 常规可部署载具刷新优化: " + spawnerModCount + " 个载具生成器（解除全局上限、单槽上限×3、3秒极速刷车，不动巨兽防撞车）");

            // 3. Conquest Early Behemoth Trigger (gameplay/gamemodes/conquest/conquest):
            //    Unlock Behemoth gate at 2% of max tickets (DivI 2 -> 50) & trigger on >= 20 ticket difference
            {
                string cqName = "gameplay/gamemodes/conquest/conquest";
                EbxAsset cqAsset = am.GetEbx(am.GetEbxEntry(cqName));
                int patchedMath = 0;
                foreach (object m in cqAsset.Objects.Where(o => o.GetType().Name == "MathEntityData"))
                {
                    object asm = GetProp(m, "Assembly");
                    IList instrs = GetProp(asm, "Instructions") as IList;
                    if (instrs == null) continue;

                    // Detect #108 (DivI by ConstI 2 gate on max tickets)
                    if (instrs.Count == 13)
                    {
                        for (int i = 0; i < instrs.Count - 1; i++)
                        {
                            string c0 = GetProp(instrs[i], "Code").ToString();
                            string c1 = GetProp(instrs[i + 1], "Code").ToString();
                            int p1 = Convert.ToInt32(GetProp(instrs[i], "Param1"));
                            if (c0 == "MathOpCode_ConstI" && p1 == 2 && c1 == "MathOpCode_DivI")
                            {
                                SetProp(instrs[i], "Param1", 50); // TicketLimit / 50 = 2% tickets!
                                patchedMath++;
                            }
                        }
                    }
                    // Detect #107 & #110 (score diff >= InputI(-628955310))
                    else if (instrs.Count == 9)
                    {
                        for (int i = 0; i < instrs.Count - 1; i++)
                        {
                            string c0 = GetProp(instrs[i], "Code").ToString();
                            string c1 = GetProp(instrs[i + 1], "Code").ToString();
                            int p1 = Convert.ToInt32(GetProp(instrs[i], "Param1"));
                            if (c0 == "MathOpCode_InputI" && p1 == -628955310 && c1 == "MathOpCode_GreaterEqI")
                            {
                                Type opType = GetPropInfo(instrs[i].GetType(), "Code").PropertyType;
                                SetProp(instrs[i], "Code", Enum.Parse(opType, "MathOpCode_ConstI"));
                                SetProp(instrs[i], "Param1", 20); // Trigger Behemoth at 20-ticket gap!
                                patchedMath++;
                            }
                        }
                    }
                }
                if (patchedMath != 3)
                    throw new InvalidOperationException("Conquest 巨兽触发节点匹配异常，期望 3 处，实际 " + patchedMath);
                if (addedNames.Add(cqName))
                    modified.Add(new ModEntry { AssetName = cqName, Asset = cqAsset });
                Console.WriteLine("  [+] " + cqName + ": 征服巨兽门槛由 50% 兵力降至 2% 兵力、分差门槛降至 20 分（开局约1分钟即可出巨兽）");
            }

            WriteFbmod(
                outPath,
                gameHead,
                "Vehicles & Behemoths Unlimited (Infinite Ammo + No CD + 3x Spawns + Early Behemoth)",
                "NieRMHY",
                "Gameplay",
                "1.0",
                "Unlimited ammo, zero overheat, instant reload & ability cooldown on all MP vehicles/behemoths/stationaries; 3x simultaneous deployable vehicle slots with 3s respawn; Conquest Behemoths deploy early (~2% tickets & 20-point gap).",
                "https://github.com/NieRMHY/BF1-MODS",
                modified);
        }

        private static void SetQualityScalable(object parent, string propName, object val)
        {
            object q = GetProp(parent, propName);
            if (q == null) return;
            foreach (string tier in new[] { "Low", "Medium", "High", "Ultra" })
                SetProp(q, tier, val);
            SetProp(parent, propName, q);
        }

        private static void SetVec3Prop(object parent, string propName, float x, float y, float z)
        {
            object v = GetProp(parent, propName);
            SetProp(v, "x", x);
            SetProp(v, "y", y);
            SetProp(v, "z", z);
            SetProp(parent, propName, v);
        }

        private static object ZeroGunSwayDispersionData(object disp)
        {
            SetProp(disp, "MinAngle", 0.0f);
            SetProp(disp, "MaxAngle", 0.0f);
            SetProp(disp, "IncreasePerShot", 0.0f);
            return disp;
        }

        private static object ZeroGunSwayDispersionModData(object mod)
        {
            SetProp(mod, "MinAngleModifier", 0.0f);
            SetProp(mod, "MaxAngleModifier", 0.0f);
            SetProp(mod, "IncreasePerShotModifier", 0.0f);
            return mod;
        }

        private static void ZeroGunSwayDispersion(EbxAsset swayAsset)
        {
            foreach (object gsd in swayAsset.Objects.Where(o => o.GetType().Name == "GunSwayData"))
            {
                IList dispList = GetProp(gsd, "Dispersion") as IList;
                if (dispList != null)
                {
                    for (int i = 0; i < dispList.Count; i++)
                        dispList[i] = ZeroGunSwayDispersionData(dispList[i]);
                }

                // Stand (NoZoom / Zoom -> BaseValue, Moving, Jumping, Sprinting)
                object stand = GetProp(gsd, "Stand");
                foreach (string zn in new[] { "NoZoom", "Zoom" })
                {
                    object z = GetProp(stand, zn);
                    foreach (string fn in new[] { "BaseValue", "Moving", "Jumping", "Sprinting" })
                        SetProp(z, fn, ZeroGunSwayDispersionData(GetProp(z, fn)));
                    SetProp(stand, zn, z);
                }
                SetProp(gsd, "Stand", stand);

                // Crouch & Prone (NoZoom / Zoom -> BaseValue, Moving)
                foreach (string stName in new[] { "Crouch", "Prone" })
                {
                    object st = GetProp(gsd, stName);
                    foreach (string zn in new[] { "NoZoom", "Zoom" })
                    {
                        object z = GetProp(st, zn);
                        foreach (string fn in new[] { "BaseValue", "Moving" })
                            SetProp(z, fn, ZeroGunSwayDispersionData(GetProp(z, fn)));
                        SetProp(st, zn, z);
                    }
                    SetProp(gsd, stName, st);
                }

                // StanceTransitionDispersion list + named stance transitions
                IList transList = GetProp(gsd, "StanceTransitionDispersion") as IList;
                if (transList != null)
                {
                    for (int i = 0; i < transList.Count; i++)
                    {
                        object tr = transList[i];
                        SetProp(tr, "MaxPenaltyValue", ZeroGunSwayDispersionData(GetProp(tr, "MaxPenaltyValue")));
                        transList[i] = tr;
                    }
                }
                foreach (string trName in new[] { "ProneToCrouch", "ProneToStand", "CrouchToProne", "CrouchToStand", "StandToProne", "StandToCrouch" })
                {
                    object tr = GetProp(gsd, trName);
                    SetProp(tr, "MaxPenaltyValue", ZeroGunSwayDispersionData(GetProp(tr, "MaxPenaltyValue")));
                    SetProp(gsd, trName, tr);
                }

                // Suppression dispersion penalties (both list and named Unzoomed/Zoomed structs)
                IList supList = GetProp(gsd, "SuppressionDispersionModifiers") as IList;
                if (supList != null)
                {
                    for (int i = 0; i < supList.Count; i++)
                        supList[i] = ZeroGunSwayDispersionModData(supList[i]);
                }
                foreach (string supName in new[] { "SuppressionModifierUnzoomed", "SuppressionModifierZoomed" })
                {
                    object sm = GetProp(gsd, supName);
                    foreach (string fn in new[] { "DispersionMod", "MovingDispersionMod", "SprintingDispersionMod" })
                        SetProp(sm, fn, ZeroGunSwayDispersionModData(GetProp(sm, fn)));
                    SetProp(gsd, supName, sm);
                }
            }
        }

        private static object CreateExplosiveEntity(EbxAsset targetAsset, VariantClonePresetSpec spec)
        {
            Type expType = TypeLibrary.GetType("VeniceExplosionEntityData");
            object exp = Activator.CreateInstance(expType);
            AssignGuid(exp, targetAsset, exportObject: true);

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
            SetProp(exp, "CameraShockwaveRadius", spec.CameraShockwaveRadius);
            SetProp(exp, "MaxOcclusionRaycastRadius", spec.MaxOcclusionRadius > 0.0f ? spec.MaxOcclusionRadius : 0.5f);
            SetProp(exp, "AllowDamageToOwner", false);
            SetProp(exp, "ApplyBlastDamageToVehiclesAndCharactersInstantly", true);
            SetProp(exp, "DisableStaticEntityOcclusion", true);
            SetProp(exp, "DisableOcclusionOutsideBlastRadius", true);
            SetProp(exp, "NoFriendliesEffectOnEnabledFriendlyFire", true);
            if (spec.ExplosionMaterialPacked != 0u)
            {
                object eMat = GetProp(exp, "MaterialPair");
                SetProp(eMat, "Packed", spec.ExplosionMaterialPacked);
                SetProp(exp, "MaterialPair", eMat);
            }
            SetProp(exp, "DetonationEffect", new PointerRef(new EbxImportReference
            {
                FileGuid = spec.FxFileGuid,
                ClassGuid = spec.FxClassGuid
            }));

            Type indType = GetPropInfo(expType, "DamageIndicationType").PropertyType;
            SetProp(exp, "DamageIndicationType", Enum.Parse(indType, "DamageIndicationType_GiverPlayer"));

            targetAsset.AddObject(exp);
            return exp;
        }

        private static object CloneEbxObjectIntoAsset(object source, EbxAsset targetAsset, bool exportObject = false)
        {
            Type t = source.GetType();
            object copy = Activator.CreateInstance(t);
            AssignGuid(copy, targetAsset, exportObject);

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
                        object nested = CloneEbxObjectIntoAsset(pr.Internal, targetAsset, exportObject: false);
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
                                dstList.Add(new PointerRef(CloneEbxObjectIntoAsset(pr.Internal, targetAsset, exportObject: false)));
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

        private static void AssignGuid(object obj, EbxAsset asset, bool exportObject)
        {
            MethodInfo setGuid = obj.GetType().GetMethod("SetInstanceGuid", BindingFlags.Public | BindingFlags.Instance);
            if (setGuid != null)
            {
                Guid exported = exportObject ? Utils.GenerateDeterministicGuid(asset.Objects, obj.GetType(), asset.FileGuid) : Guid.Empty;
                setGuid.Invoke(obj, new object[] { new AssetClassGuid(exported, -1) });
            }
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
            List<ModEntry> ebxEntries,
            List<CustomModEntry> customEntries = null)
        {
            var dataBlobs = new List<byte[]>();
            // Tuple: name, resourceIndex, sha1, uncompressedSize, handlerHash
            var resMeta = new List<Tuple<string, int, Sha1, long, int>>();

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
                resMeta.Add(Tuple.Create(entry.AssetName.ToLowerInvariant(), idx, sha1, (long)rawEbx.Length, 0));
            }

            if (customEntries != null)
            {
                foreach (CustomModEntry ce in customEntries)
                {
                    // Custom handler resources (e.g. FsLocalizationResource) store raw ModifiedResource.Save() bytes uncompressed
                    Sha1 sha1 = Utils.GenerateSha1(ce.Data);
                    int idx = dataBlobs.Count;
                    dataBlobs.Add(ce.Data);
                    resMeta.Add(Tuple.Create(ce.AssetName.ToLowerInvariant(), idx, sha1, (long)ce.Data.Length, ce.HandlerHash));
                }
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

                // 5 empty embedded slots (Icon + Screenshot0..3) + N EBX/Custom resources
                w.Write(5 + resMeta.Count);
                foreach (string emb in new[] { "Icon", "Screenshot0", "Screenshot1", "Screenshot2", "Screenshot3" })
                {
                    w.Write((byte)ModResourceType.Embedded);
                    w.Write(-1);
                    w.WriteNullTerminatedString(emb);
                    w.Write(0); // addedBundles count
                }

                foreach (var meta in resMeta)
                {
                    w.Write((byte)ModResourceType.Ebx);
                    w.Write(meta.Item2);                 // resourceIndex
                    w.WriteNullTerminatedString(meta.Item1);
                    w.Write(meta.Item3);                 // sha1
                    w.Write(meta.Item4);                 // uncompressed size
                    w.Write((byte)0);                    // flags
                    w.Write(meta.Item5);                 // handlerHash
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

        private static void VerifyFbmod(string modPath, AssetManager am, string frostyDir, List<CustomModEntry> customEntries)
        {
            FrostyMod mod = new FrostyMod(modPath);
            int ebxCount = 0;
            int customCount = 0;
            int fsLocHandlerHash = Frosty.Hash.Fnv1.HashString("fsuitextdatabase");

            foreach (BaseModResource res in mod.Resources)
            {
                if (res.Type == ModResourceType.Ebx && res.ResourceIndex >= 0)
                {
                    if (res.HasHandler)
                    {
                        if (res.Handler != fsLocHandlerHash)
                            throw new InvalidDataException("未知 CustomHandler 哈希: " + res.Name + " handler=0x" + res.Handler.ToString("X8"));

                        byte[] rawMod = mod.GetResourceData(res);
                        Assembly fsLocAsm = Assembly.LoadFrom(Path.Combine(frostyDir, "Plugins", "FsLocalizationPlugin.dll"));
                        Type handlerType = fsLocAsm.GetType("FsLocalizationPlugin.FsLocalizationCustomActionHandler");
                        object handler = Activator.CreateInstance(handlerType);
                        object loadedMod = handlerType.GetMethod("Load").Invoke(handler, new object[] { null, rawMod });

                        // Live end-to-end test: apply ModifyHistogram + ModifyChunk on real game chunks and decode every renamed skin!
                        EbxAsset locEbx = am.GetEbx(am.GetEbxEntry(res.Name));
                        Guid bc = (Guid)GetProp(locEbx.RootObject, "BinaryChunk");
                        Guid hc = (Guid)GetProp(locEbx.RootObject, "HistogramChunk");
                        byte[] origBin, origHist;
                        using (Stream s = am.GetChunk(am.GetChunkEntry(bc))) using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); origBin = ms.ToArray(); }
                        using (Stream s = am.GetChunk(am.GetChunkEntry(hc))) using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); origHist = ms.ToArray(); }

                        object histVals = handlerType.GetMethod("ModifyHistogram", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(handler, new object[] { origHist, loadedMod });
                        byte[] newBin = (byte[])handlerType.GetMethod("ModifyChunk", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(handler, new object[] { origBin, loadedMod, histVals });

                        List<ushort> histTable = ReadLocHistogram(am, res.Name);
                        var decoded = new Dictionary<uint, string>();
                        using (NativeReader br = new NativeReader(new MemoryStream(newBin)))
                        {
                            br.ReadUInt(); br.ReadUInt(); uint cnt = br.ReadUInt(); uint doff = br.ReadUInt(); uint soff = br.ReadUInt();
                            br.Position = doff + 8;
                            var ids = new uint[cnt]; var offs = new uint[cnt];
                            for (int i = 0; i < cnt; i++) { ids[i] = br.ReadUInt(); offs[i] = br.ReadUInt(); }
                            var expectedEntry = customEntries != null ? customEntries.FirstOrDefault(c => c.AssetName.Equals(res.Name, StringComparison.OrdinalIgnoreCase)) : null;
                            if (expectedEntry != null && expectedEntry.ExpectedLocStrings != null)
                            {
                                var idToOff = new Dictionary<uint, uint>();
                                for (int i = 0; i < cnt; i++) idToOff[ids[i]] = offs[i];
                                foreach (var kv in expectedEntry.ExpectedLocStrings)
                                {
                                    if (!idToOff.ContainsKey(kv.Key))
                                        throw new InvalidDataException("修改后本地化 Chunk 缺失词条 0x" + kv.Key.ToString("X8") + " in " + res.Name);
                                    br.Position = soff + 8 + idToOff[kv.Key];
                                    var rawStr = new List<byte>();
                                    while (true) { byte b = br.ReadByte(); if (b == 0) break; rawStr.Add(b); }
                                    string actual = DecodeLocBytes(rawStr.ToArray(), histTable);
                                    if (actual != kv.Value)
                                        throw new InvalidDataException("本地化回环校验不一致 (" + res.Name + " 0x" + kv.Key.ToString("X8") + "): 期望 '" + kv.Value + "' 实际 '" + actual + "'");
                                    decoded[kv.Key] = actual;
                                }
                            }
                        }

                        Console.WriteLine("  [VERIFY LOC OK] " + res.Name + " -> handler=FsLocalization, chunk " + origBin.Length + "->" + newBin.Length + " bytes, verified=" + decoded.Count + " strings (100% lossless)");
                        customCount++;
                        continue;
                    }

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
                        ValidateBinaryEbxLayout(res.Name, raw);
                        Console.WriteLine("  [VERIFY OK] " + res.Name + " -> objects=" + objCount + ", deps=" + parsed.Dependencies.Count() + " (layout & arrays 100% valid)");
                    }
                    ebxCount++;
                }
            }
            if (ebxCount == 0 && customCount == 0)
                throw new InvalidDataException("未检测到任何 EBX 资源: " + modPath);
        }

        private static void ValidateBinaryEbxLayout(string assetName, byte[] b)
        {
            uint strOff = BitConverter.ToUInt32(b, 4);
            uint impCnt = BitConverter.ToUInt32(b, 12);
            ushort instCnt = BitConverter.ToUInt16(b, 16);
            ushort expCnt = BitConverter.ToUInt16(b, 18);
            ushort clsCnt = BitConverter.ToUInt16(b, 22);
            ushort fldCnt = BitConverter.ToUInt16(b, 24);
            ushort tnLen = BitConverter.ToUInt16(b, 26);
            uint strLen = BitConverter.ToUInt32(b, 28);
            uint arrCnt = BitConverter.ToUInt32(b, 32);

            int pos = 64 + (int)impCnt * 32;
            if (pos % 16 != 0) pos += 16 - (pos % 16);
            int tnStart = pos; pos += tnLen;
            int fldStart = pos; pos += fldCnt * 16;
            int clsStart = pos; pos += clsCnt * 16;
            int instStart = pos;

            var names = new Dictionary<uint, string>();
            int p = tnStart;
            while (p < tnStart + tnLen)
            {
                int end = Array.IndexOf<byte>(b, 0, p);
                if (end < 0 || end >= tnStart + tnLen) break;
                if (end > p)
                {
                    string s = System.Text.Encoding.ASCII.GetString(b, p, end - p);
                    uint h = 5381;
                    foreach (char c in s) h = (h * 33) ^ (byte)c;
                    names[h] = s;
                }
                p = end + 1;
            }

            // 1. Assert every class's fields are in strictly non-decreasing DataOffset order (guards against .NET 4.x GetProperty MRU reordering!)
            for (int ci = 0; ci < clsCnt; ci++)
            {
                int co = clsStart + ci * 16;
                uint ch = BitConverter.ToUInt32(b, co);
                int fi = BitConverter.ToInt32(b, co + 4);
                byte fc = b[co + 8];
                ushort ct = BitConverter.ToUInt16(b, co + 10);
                if (((ct >> 4) & 0x1F) == 8) continue; // enum
                uint prevOff = 0;
                for (int k = 0; k < fc; k++)
                {
                    int fo = fldStart + (fi + k) * 16;
                    uint fh = BitConverter.ToUInt32(b, fo);
                    uint foff = BitConverter.ToUInt32(b, fo + 8);
                    string fn = names.ContainsKey(fh) ? names[fh] : "";
                    if (fn == "$") continue;
                    if (foff < prevOff)
                        throw new InvalidDataException(string.Format("EBX 字段偏移乱序: {0} -> {1}.{2} (off={3} < prev={4})",
                            assetName, names.ContainsKey(ch) ? names[ch] : "?", fn, foff, prevOff));
                    prevOff = foff;
                }
            }

            // 2. Assert every EbxFieldType.Array index in every instance is within [0, arrCnt)
            int dpos = (int)(strOff + strLen);
            for (int i = 0; i < instCnt; i++)
            {
                ushort cIdx = BitConverter.ToUInt16(b, instStart + i * 4);
                ushort cnt = BitConverter.ToUInt16(b, instStart + i * 4 + 2);
                bool isExp = i < expCnt;
                byte align = b[clsStart + cIdx * 16 + 9];
                ushort sz = BitConverter.ToUInt16(b, clsStart + cIdx * 16 + 12);
                for (int j = 0; j < cnt; j++)
                {
                    while (dpos % align != 0) dpos++;
                    if (isExp) dpos += 16;
                    int objStart = dpos;
                    if (align != 4) dpos += 8;
                    int fieldBase = (align != 4) ? objStart : (objStart - 8);
                    Action<int, int> checkArr = null;
                    checkArr = (ci, bOff) =>
                    {
                        int fi = BitConverter.ToInt32(b, clsStart + ci * 16 + 4);
                        byte fc = b[clsStart + ci * 16 + 8];
                        for (int k = 0; k < fc; k++)
                        {
                            int fo = fldStart + (fi + k) * 16;
                            uint fh = BitConverter.ToUInt32(b, fo);
                            ushort ftype = BitConverter.ToUInt16(b, fo + 4);
                            ushort fcr = BitConverter.ToUInt16(b, fo + 6);
                            uint foff = BitConverter.ToUInt32(b, fo + 8);
                            string fn = names.ContainsKey(fh) ? names[fh] : "";
                            int ft = (ftype >> 4) & 0x1F;
                            if (fn == "$") checkArr(fcr, bOff + (int)foff - 8);
                            else if (ft == 2) checkArr(fcr, bOff + (int)foff);
                            else if (ft == 4)
                            {
                                uint aidx = BitConverter.ToUInt32(b, bOff + (int)foff);
                                if (aidx >= arrCnt)
                                    throw new InvalidDataException(string.Format("EBX 数组索引越界: {0} field={1} aidx={2} >= arrCnt={3}", assetName, fn, aidx, arrCnt));
                            }
                        }
                    };
                    checkArr(cIdx, fieldBase);
                    dpos = objStart + sz - 8;
                    if (align != 4) dpos += 8;
                    while (dpos % align != 0) dpos++;
                }
            }
        }

        // Cache GetProperties() per type instead of calling Type.GetProperty(name) to avoid .NET 4.x RuntimeTypeCache MRU reordering!
        private static readonly Dictionary<Type, Dictionary<string, PropertyInfo>> propCache = new Dictionary<Type, Dictionary<string, PropertyInfo>>();

        private static PropertyInfo GetPropInfo(Type t, string propName)
        {
            Dictionary<string, PropertyInfo> map;
            if (!propCache.TryGetValue(t, out map))
            {
                map = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
                foreach (PropertyInfo pi in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (!map.ContainsKey(pi.Name))
                        map[pi.Name] = pi;
                }
                propCache[t] = map;
            }
            PropertyInfo p;
            if (!map.TryGetValue(propName, out p))
                throw new MissingMemberException(t.Name, propName);
            return p;
        }

        private static object GetProp(object obj, string propName)
        {
            return GetPropInfo(obj.GetType(), propName).GetValue(obj);
        }

        private static void SetProp(object obj, string propName, object value)
        {
            PropertyInfo p = GetPropInfo(obj.GetType(), propName);
            if (value != null && p.PropertyType != value.GetType() && p.PropertyType.IsPrimitive)
                value = Convert.ChangeType(value, p.PropertyType);
            p.SetValue(obj, value);
        }
    }
}
