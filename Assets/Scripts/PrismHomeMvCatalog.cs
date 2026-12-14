using System.Collections.Generic;
using UnityEngine;

internal static class PrismHomeMvCatalog
{
    internal static readonly Part LobbyPlacement = new("WEQVPEI243VGIULUZCDKP4XRQA", "bgmodel_0010_presetpos.prefab");

    internal sealed class Part
    {
        internal readonly string Bundle, Address;
        internal Part(string bundle, string address) { Bundle = bundle; Address = address; }
    }

    internal sealed class Actor
    {
        internal readonly string Character;
        internal readonly Part Body, Head, Hair, Motion, Accessory;
        internal readonly bool HasRootMotion;
        internal readonly Vector3 Position;
        internal readonly float RotationY;
        internal readonly string RightHandAttachment;
        internal Actor(string character, Part body, Part head, Part hair, Part motion, bool hasRootMotion = false,
            Part accessory = null, Vector3 position = default, float rotationY = 0f, string rightHandAttachment = null)
        {
            Character = character; Body = body; Head = head; Hair = hair;
            Motion = motion; HasRootMotion = hasRootMotion; Accessory = accessory;
            Position = position; RotationY = rotationY; RightHandAttachment = rightHandAttachment;
        }
    }

    internal sealed class Scene
    {
        internal readonly string Key, Bundle, CameraFile;
        internal readonly CameraFormat Camera;
        internal readonly int EndFrame;
        internal readonly Actor[] Actors;
        internal readonly string Label;
        internal readonly bool UsePrefabCamera, HasAnimatedProp;
        internal readonly string StaticKeyPath;
        internal readonly string LobbyLayout, LobbyCamera;
        internal readonly float LobbyFieldOfView;
        internal bool IsLobby => LobbyLayout != null;
        internal Scene(string key, string bundle, string label, string cameraFile, CameraFormat camera,
            int endFrame, Actor[] actors, bool usePrefabCamera = false, bool hasAnimatedProp = false,
            string staticKeyPath = null)
        {
            Key = key; Bundle = bundle; CameraFile = cameraFile; Camera = camera;
            EndFrame = endFrame; Actors = actors;
            Label = "主界面待机 · " + label;
            UsePrefabCamera = usePrefabCamera;
            HasAnimatedProp = hasAnimatedProp;
            StaticKeyPath = staticKeyPath;
        }
        internal Scene(string key, string label, string layout, string camera, Actor[] actors, float fieldOfView = 0f)
        {
            Key = key;
            Label = "主界面休息室 · " + label;
            Bundle = "YIKO3VPITDVQU77735SKE36QCE";
            LobbyLayout = layout;
            LobbyCamera = camera;
            LobbyFieldOfView = fieldOfView;
            Actors = actors;
            EndFrame = 240;
            StaticKeyPath = "Office_Living/Directional Light";
        }
        internal string Address => IsLobby ? "bgmodel_0010.prefab" : Key + ".prefab";
        internal string Cast => string.Join(" / ", System.Array.ConvertAll(Actors,
            actor => CharacterDatabase.CharIdToName(actor.Character.TrimStart('0'))));
    }

    internal sealed class CameraFormat
    {
        internal readonly string Sha256;
        internal readonly int PackedBytes, DecodedBytes;
        internal CameraFormat(string sha256, int packedBytes, int decodedBytes)
        { Sha256 = sha256; PackedBytes = packedBytes; DecodedBytes = decodedBytes; }
    }

    // These two original Home casts use individually authored clothes, hair and motion.
    static readonly Actor[] ToruAndMadoka = {
        new("20", new("MPROWF3XUHSQBGFP4OGZ6P3B2Y", "m_dress_0023_20sc01_00.prefab"),
            new("O2JWFNARYNKO77PWJ7DCZIM7HQ", "m_head_20.prefab"), new("Y3NK2LRWP2OTSMPFXWVE6UPGUY", "m_hair_20_001_00000.prefab"),
            new("I2UNNAFRYQSE3TL5Q75WWE5WZI", "mot_h0606001_20.anim"), true),
        new("21", new("NVJRRWYUPCIDX3VPV7ZC4FZNLQ", "m_dress_0024_21sc01_00.prefab"),
            new("C2DB44O7CO56MQN54IAJLSJC3Q", "m_head_21.prefab"), new("XJV2U7YCLXGHWFC6UW7GI7YM5U", "m_hair_21_001_00000.prefab"),
            new("D5BWKXJUPUAEFVF6DF2E7I7TTY", "mot_h0606001_21.anim"), true,
            new("HPPW6XCZ6LSGGZEE7GOVKHSNBE", "m_acce_31121_nonedr_00_21.prefab"), rightHandAttachment: "RightHandAttach")
    };

    static readonly Actor[] KoitoAndHinana = {
        new("22", new("RMCLMBLBZHBP5QWRQIO6VSC2BA", "m_dress_0025_22sc01_00.prefab"),
            new("IGXBNP26RWBB7IXFIE5L4S3NIQ", "m_head_22.prefab"), new("HZKJSNUIAPXXF7S3XUPNCEQ6B4", "m_hair_22_001_00000.prefab"),
            new("BP44ZXJCVUYRNVCFWKCTQXJ6PA", "mot_h0606002_22.anim"), false),
        new("23", new("ZRXLWR74WLLS27NAY6DZK56YH4", "m_dress_0026_23sc01_00.prefab"),
            new("3XVN5RXWQ6FHFA5ZD2XKN226XQ", "m_head_23.prefab"), new("OGZIIY34OXOPGBO52UTRGH3DBM", "m_hair_23_001_00000.prefab"),
            new("OHLJPQLN2XE25VBESEHQ3JA62M", "mot_h0606002_23.anim"), false)
    };

    static readonly Actor[] IlluminationStars = {
        new("01", new("ULT337R3V7QQYI7MGQFCH3ZCOQ", "m_dress_0004_01sc01_00.prefab"),
            new("3AN4FIKXWPSUNIKZJLZJJA3LZ4", "m_head_01.prefab"), new("4W34PHADY65HVQXIJXWPD27E5E", "m_hair_01_001_00000.prefab"),
            new("3WJ4CIU3GVNE3DW6GZZFLKGGWY", "mot_h0101001_01.anim")),
        new("02", new("FOXUEC5MGZXELRKMNQPODJI5V4", "m_dress_0005_02sc01_00.prefab"),
            new("UVBQSI5SRS6F4Q4RR6JZIKDPBE", "m_head_02.prefab"), new("IOBIZNJF6XRGQX6LJIZ37442KI", "m_hair_02_001_00000.prefab"),
            new("4APFPO2H5WWF7WLDZJEFN5GC2Q", "mot_h0101001_02.anim")),
        new("03", new("FYI5GYRUQIRWAITUANT3ENQVSA", "m_dress_0006_03sc01_00.prefab"),
            new("4NNPR7TPFHD6OIWLUOSGLYQ23Y", "m_head_03.prefab"), new("OUIRJ3537XX7FCGM42GEGCKIWM", "m_hair_03_001_00000.prefab"),
            new("YJC3YLVU4PNBCSBYJU76X4CGY4", "mot_h0101001_03.anim")),
    };

    static readonly Actor[] JuriNatsuhaRinze = {
        new("11", new("LGGHM4Y275IYT347M766QP44U4", "m_dress_0014_11sc01_00.prefab"),
            new("H24VDOZTOEJJSRVUC6ZHAYCXNM", "m_head_11.prefab"), new("OOBIIQOPEIYPHDDLZLCM73IYWY", "m_hair_11_001_00000.prefab"),
            new("DAXNH7OUQCEG2UUEXMJ27VLGTM", "mot_h0103001_01.anim"), accessory: new("PSMSFD6WEHNC2D4SUPSFAKTXFI", "m_acce_21008_nonedr_00_11.prefab"), position: new(0f, 0f, 1f)),
        new("13", new("LSDJTBA5UNSBLYBFYDR4S6BUME", "m_dress_0016_13pl01_00.prefab"),
            new("MSDAYFJTUA4K7QENAFZ3BZCKCM", "m_head_13.prefab"), new("S4T426XHZCITVLUBFFR7EFT5DA", "m_hair_13_001_00000.prefab"),
            new("6WGJNRACBU47S6V2GDLRP2QITE", "mot_h0103001_02.anim"), accessory: new("UI3UZ7IXXFFSO5TNUAX4ZSYD6A", "m_acce_21009_nonedr_00_13.prefab"), position: new(0f, 0f, 1f)),
        new("12", new("24HQOEK2TUQ6VDJTAGNCGGNX6Y", "m_dress_0015_12pl01_00.prefab"),
            new("EN3ABTLSNBD7KYSOX47GVEPLHY", "m_head_12.prefab"), new("VWKERA7ELSPPN5CI2T6D45SIEQ", "m_hair_12_001_00000.prefab"),
            new("WGPZXSB5AKRANOUGA7R7Z3GJFE", "mot_h0103001_03.anim"), accessory: new("3EJXIAVYAC2Z2M2MK3OST6UCJA", "m_acce_01008_nonedr_00_12.prefab"), position: new(0.2f, 0f, 1.2f)),
    };

    static readonly Actor[] KoganeSakuyaMamimi = {
        new("04", new("DRIQKTCURR3G5ZYYRCUD223XOM", "m_dress_0164_04pl01_00.prefab"),
            new("A7N64UVX7KNPI3SIG6TGA6ZGNY", "m_head_04.prefab"), new("WBISTYAEJIIXTO3HLI2NDSTZOQ", "m_hair_04_003_00000.prefab"),
            new("D7MM2OUEQ5KCXZSSMEFKFMN7LM", "mot_h0202001_01.anim"), accessory: new("EKUKE7ASQ535XWC4SDLTMIOW2A", "m_acce_01006_nonedr_00_04.prefab"), position: new(-0.05f, 0f, 0.15f)),
        new("06", new("BRYD6F3VB7YKGHNDU2CQPUXSHQ", "m_dress_0009_06sc01_00.prefab"),
            new("E6Q5K2ICTFI737IORMACRV3M6Q", "m_head_06.prefab"), new("HKTOLHQK4KS2WUAKYRGQJVMWLA", "m_hair_06_001_00000.prefab"),
            new("RNWKAPTPHJVK5JDOJWRF3RLXFM", "mot_h0202001_02.anim"), accessory: new("MT4HSHQDJHGTDG4X5HAGAJUTHY", "m_acce_21011_nonedr_00_06.prefab"), position: new(0.1f, 0f, 0f)),
        new("05", new("O2Y4AH7UYUMS52ASIG3IPJDIX4", "m_dress_0160_05sc01_00.prefab"),
            new("MUHROSB5E2HE3VNPVKH7VLQSRI", "m_head_05.prefab"), new("ADQ5P7GCBZVZL3ZQYOYNJH26PU", "m_hair_05_001_00000.prefab"),
            new("55NEYUBICJPQFEWXWWNVQ23NXY", "mot_h0202001_03.anim"), accessory: new("NLYLLNUFWPILEPAG7FKMBROVDU", "m_acce_21007_nonedr_00_05.prefab"), position: new(-0.06f, 0f, -0.42f)),
    };

    static readonly Actor[] MitsumineAndKiriko = {
        new("07", new("JPE2YY2D56W5VRUO2TDCPHUUF4", "m_dress_0010_07pl01_00.prefab"),
            new("DWUPNVU2O672JINEHKHMXT7VSI", "m_head_07.prefab"), new("3B3C6ZZCC2RWCQ34G7NMUDIWQI", "m_hair_07_003_40010.prefab"),
            new("XZONCDSKT2OKA75OAEFQSUU5JY", "mot_h0302001_01.anim"), accessory: new("O2VGFSORHTCU3JBNY3YRQEGNTA", "m_acce_11002_nonedr_00_07.prefab"), position: new(-4.4f, -0.12f, 6f), rotationY: 180f),
        new("08", new("5PGJZHSQLE6TMSHTG7DMSL5ADQ", "m_dress_0147_08pl01_00.prefab"),
            new("KHMUTG57RCWHSJZ7CF67N3QJSM", "m_head_08.prefab"), new("65PX5APGW6J3EPO6ZS2NQKW6LY", "m_hair_08_001_00000.prefab"),
            new("RCH6H75AVBGFUFJKBBG7CO3F24", "mot_h0302001_02.anim"), accessory: new("UBTOHRHZN5PICGPMTU252RUTWA", "m_acce_91001_nonedr_00_08.prefab"), position: new(-4.7f, 0.05f, 6f), rotationY: 180f),
    };

    static readonly Actor[] KahoAndChiyoko = {
        new("09", new("R2GK72ZPLP4AN7ZXKXOUBCJ3K4", "m_dress_0012_09pl01_00.prefab"),
            new("JSMBW7GB3U3MOSLTYEHSRTVNRA", "m_head_09.prefab"), new("FVWT5HATQLZBO4XWZUGPXAKB2I", "m_hair_09_001_00000.prefab"),
            new("4BW5MQVIOWCADILGMU7B4MAHIU", "mot_h0403002_09.anim")),
        new("10", new("GCPAZTFZ6HXAVQJ7UTMHLULBW4", "m_dress_0013_10sc01_00.prefab"),
            new("6VEIOCGLZAQTBW7XKWNIZGVTUE", "m_head_10.prefab"), new("SQLLGX4ZVFBNYYNDMJBWRIRWGY", "m_hair_10_001_00000.prefab"),
            new("2RLSC6QJXAUXHHVCHSHLCB55XA", "mot_h0403002_10.anim")),
    };

    static readonly Actor[] Alstroemeria = {
        new("14", new("5SHOCNQZS5RUZIDQMCRBBD4UAE", "m_dress_0017_14sc01_00.prefab"),
            new("O5OVEUWQ77RVRHITQ2BU4NYWLU", "m_head_14.prefab"), new("LGQVFIT3JWZAIUJDRPJAAOSTDY", "m_hair_14_001_00000.prefab"),
            new("GNHRXJPWO5D3FMP2PUZKTSOMQE", "mot_h0404001_14.anim")),
        new("15", new("BFDPVCBSDQ5F2ZRPJTVWXYV6QA", "m_dress_0018_15sc01_00.prefab"),
            new("BDUAHPL63NKN7NBZE3MGNZCF3M", "m_head_15.prefab"), new("IWJZ537RN5NYBK464GU2TIJ3AE", "m_hair_15_001_00000.prefab"),
            new("F4BYXTCVZQNTUILHGC4CW3OWDM", "mot_h0404001_15.anim")),
        new("16", new("KEZ66YFM3HM33SE4GUUU2V53EU", "m_dress_0019_16pl01_00.prefab"),
            new("RUSNSZSAS6DEBFNB5DK4B3LAPY", "m_head_16.prefab"), new("SKAJ7AXB3CO4RXZMNOV42QV7AI", "m_hair_16_001_00000.prefab"),
            new("ZECSD6J3PH3WCKAEGXB2TBEK6Q", "mot_h0404001_16.anim"), position: new(0f, 0f, 0.365f)),
    };

    static readonly Actor[] Hazuki = {
        new("90", new("VMNMIMNGP76QLUZ3VTCF7G7Z4U", "m_dress_0707_90pl01_00.prefab"),
            new("NNUTWX4GXQQH5QZ33DAX6UM4TI", "m_head_90.prefab"), new("3ZEHIXG6KJMGDYYKMGMNTFDZ3E", "m_hair_90_001_00000.prefab"),
            new("2M4B2V44QCNMAHBHY6477QLUBI", "mot_h0490001_90.anim"), hasRootMotion: true),
    };

    static readonly Actor[] Straylight = {
        new("17", new("D3CSBASQJ6YQNOZSPGR4AQDFG4", "m_dress_0020_17sc01_00.prefab"),
            new("2NGWMSCFE5BOJWCPO4DPRFNALM", "m_head_17.prefab"), new("SEYOJEFSC7APRRQEMI3JBII5SI", "m_hair_17_001_00000.prefab"),
            new("QHW2OQREKK5226SV6IOKMGXCTQ", "mot_h0505001_17.anim"), position: new(0f, 0.01f, 0f)),
        new("18", new("NZUZ7OCEJ7N2HNEWYV7YUN5XWI", "m_dress_0021_18pl01_00.prefab"),
            new("6RSREOSPEZX7TUOQCQ3LDESBTU", "m_head_18.prefab"), new("HTH3DDIQBVTMM7YUNPTCAQSNXY", "m_hair_18_001_00000.prefab"),
            new("YNZHN65T3EVDI66722GNHB2LCY", "mot_h0505001_18.anim")),
        new("19", new("OIMV3SJAOLV5BZXKGHFT63ZPCI", "m_dress_0022_19sc01_00.prefab"),
            new("RXBERFVXCIG7ZMYQUHQJ7IT5P4", "m_head_19.prefab"), new("3ZQDVZB6AN72CSTI5XO5DAWGZU", "m_hair_19_001_00000.prefab"),
            new("U2ZZPGFLIS4QHLPGT5FI3YYGK4", "mot_h0505001_19.anim"), position: new(0f, 0.03f, 0f)),
    };

    static readonly Actor[] Shis = {
        new("24", new("PKJPT6JTYMTOMUK64RHEWT7OZY", "m_dress_0556_jrsy05_00.prefab"),
            new("3K3PTMAXQHX7D4F3IHJTKIEOVU", "m_head_24.prefab"), new("WBXUKEO34AV5TGSIOMYQKZLIAY", "m_hair_24_001_00000.prefab"),
            new("QG3QQVTXPQT2DCNAG2YBCG4A7Q", "mot_h0707001_24.anim")),
        new("25", new("3QA3TX5DIUCXMR3S7XEPVCTHF4", "m_dress_0555_jrsy04_00.prefab"),
            new("RH25GE2B47PKNV755GEF2E7CWU", "m_head_25.prefab"), new("Z5YA3CIADJMGJJRFSJR6WI2XB4", "m_hair_25_001_00000.prefab"),
            new("LKVNNORTOFA44CH4E77K4N6OBM", "mot_h0707001_25.anim"), position: new(0f, 0.023f, 0f)),
    };

    static readonly Actor[] Cometik = {
        new("26", new("BKQTDMGYI4GYFQ4BN3NS7GX5GQ", "m_dress_0188_26pl01_00.prefab"),
            new("TY6LSU4SN3OAH4RD2WIL5KPLUY", "m_head_26.prefab"), new("ZY4KDTCYNUKBPVZCKZMPPM245Q", "m_hair_26_001_00000.prefab"),
            new("54F23QLVQIBNB5GTLRD7WKNIRI", "mot_h0808001_26.anim"), position: new(0f, 0f, 0.1f)),
        new("27", new("VHINKTULG5XRYQL7TCB6KBLKSE", "m_dress_0191_27pl01_00.prefab"),
            new("7VQOMD6TSUMRQ42STI5WMA2JEE", "m_head_27.prefab"), new("HI3TYXGKQT4JIEICQBPOGPGRJA", "m_hair_27_001_00000.prefab"),
            new("4OUY62UEAH7L2PKQ3T4PVWF6TU", "mot_h0808001_27.anim"), position: new(0f, 0f, -0.25f)),
        new("28", new("QPDDAJRNSC3I5JDQJEOLNGJCWE", "m_dress_0192_28pl01_00.prefab"),
            new("S2RAIXYSEJCXZHCMO6JZOW3CCU", "m_head_28.prefab"), new("WO3IRUFOCBGI3OLXSCPBY7SWFE", "m_hair_28_001_00000.prefab"),
            new("FKIOI35MZSY6LDTD5FIBOORHB4", "mot_h0808001_28.anim"), accessory: new("DMYEVZV6EMGTHXRMLK7TTP5TYU", "m_acce_00192_28pl01_00_28.prefab"), position: new(0f, 0f, -0.25f)),
    };

    static readonly CameraFormat FirstRoofCamera = new("b8e25806d22c9a6ad013483d7af6680aac6bbb555c1dd9b3fdcfbb63a75b478c", 897, 2095);
    static readonly CameraFormat SecondRoofCamera = new("02ec1a49fd263e0e439f11af3422707d0ec7b99830ee1891164aa3f4fe29b806", 849, 2055);

    internal static readonly IReadOnlyList<Scene> Scenes = new Scene[] {
        new("home_lobby_01", "单人沙发", "Character00", "Camera01", new[] { IlluminationStars[0] }),
        new("home_lobby_05", "五人待机", "Character05", "Camera02",
            new[] { IlluminationStars[0], IlluminationStars[1], IlluminationStars[2], KahoAndChiyoko[0], KahoAndChiyoko[1] },
            fieldOfView: 30f),
        new("home_0101001", "WKKP3CJTN6GTSNVAWX6BXMN6IY", "厨房", "23FZ4QX2AM6JBM7FD4RWPYARH4",
            new("a465ce95c3c41e1de39af6379dc270ffd67846cd8d4206fe3c282a31f87fe0b5", 886, 2086), 4500, IlluminationStars),
        new("home_0103001", "23J2WG6XPQ3HPORJEEAKBEAJVY", "厨房", "7ADEYPFBAIZLYSFSPZQDRR723I",
            new("a465ce95c3c41e1de39af6379dc270ffd67846cd8d4206fe3c282a31f87fe0b5", 886, 2086), 4500, JuriNatsuhaRinze),
        new("home_0202001", "6SCXDFFS4OQZYOARNEEQEMDWMU", "储物间 · 开帘", "LMXHLQWAWOJXQV2C2BB4GK4YJY",
            new("db00e7c1c0891352cf3ae1412e73249dd22e88925bf338f1457f02d6bb2beaea", 949, 2275), 3300, KoganeSakuyaMamimi,
            staticKeyPath: "Directional Light"),
        new("home_0202001_01", "LECR2L6GFAG7GQE5Y7HXPBCF5I", "储物间 · 闭帘", "ZFBHAXJP467JMXIU36TZCGXOXE",
            new("db00e7c1c0891352cf3ae1412e73249dd22e88925bf338f1457f02d6bb2beaea", 949, 2275), 3300, KoganeSakuyaMamimi),
        new("home_0302001", "AP5IQ2L4ASXT6VWH74YRI5WVZU", "事务所", "MBVLRZT6CKZZBXOWYJ26VFE4VY",
            new("a3d13431b21f78f9d7f2c95b284c214843b337fbc81ba43a27aab6aa664d8652", 773, 1870), 3000, MitsumineAndKiriko),
        new("home_0403002", "KNPTOLT2MPIOZKDH2LURA7JVKU", "事务所", "Z7BVXR3W5BJD3YPXIGUXRNV7AY",
            new("a0be3eb3365327909f2d4ddac2b1f293d912fb8c15254480ee554e234170fd43", 904, 2104), 3300, KahoAndChiyoko),
        new("home_0404001", "FQAULC7CRCV7V5P4FVJ3N5GCRQ", "事务所", "SF42XAVNHL4O2K3EB5RJ4HBJTY",
            new("c05beaca5304795357aed639912013792ea7da24df74239e5e575106e1e8ec67", 903, 2099), 4000, Alstroemeria),
        new("home_0490001", "P5DVVW6ZWFS3WKBPRLNQWZBF4Q", "事务所", "XJ6IDDXOHB7FBKETPMQ5RB5IA4",
            new("b5d0a1c8c55924001d8ce749f28037e8372fc958b89828c407befb57443b81de", 907, 2104), 2600, Hazuki),
        new("home_0505001", "OBOXX72J5BPMSFDZZTAHK6ZODM", "办公室 · 亮灯", "2NNI56AVDF5RW7KMWTTYJAECWY",
            new("9d3603a5990f41bffbe8ae44f5445cba55517e4c71fee9427c1c12158483fc56", 895, 2101), 3500, Straylight),
        new("home_0505001_01", "I2QRQF2RPSPQMKZQYPYXFGK6BA", "办公室 · 暗光", "QZUHU5PZ37M2YMQYKWGE6I4SEI",
            new("9d3603a5990f41bffbe8ae44f5445cba55517e4c71fee9427c1c12158483fc56", 895, 2101), 3500, Straylight),
        new("home_0606001", "DAPP72UUXNXDBM6AELZ7ZRDFQY", "白天", "2OKCB3R7RJ5IIXOOXBYUSS34GQ", FirstRoofCamera, 3000, ToruAndMadoka, usePrefabCamera: true),
        new("home_0606001_01", "PGBZXUXIQN5TPEGOTRTG2GYWEM", "黄昏", "TVDXEIAEUHDQ44IOG6YSH6FMUY", FirstRoofCamera, 3000, ToruAndMadoka, usePrefabCamera: true),
        new("home_0606001_02", "FY2FJS6PHBPMTBPSZLYH2CJNVM", "夜晚", "LCNPO3XHDDPYULKFXGR5QSJEQQ", FirstRoofCamera, 3000, ToruAndMadoka, usePrefabCamera: true),
        new("home_0606002", "PAIJUXJNMW6ZJKCX27SLGDBR6Q", "白天", "5Q27WAZS55IUHJPGPPAZUJW5BU", SecondRoofCamera, 3200, KoitoAndHinana, usePrefabCamera: true),
        new("home_0606002_01", "IRIOVUPQY63ZRDIY4CUZ5Y5SWM", "黄昏", "Q244GSYPVFD6PSVBRBO7R3NQTA", SecondRoofCamera, 3200, KoitoAndHinana, usePrefabCamera: true),
        new("home_0606002_02", "FLPJRHVY7NZ7RXLRRDSB2ZPGIQ", "夜晚", "ICTC3QIIQIHFMSSWFWDI7WGGFU", SecondRoofCamera, 3200, KoitoAndHinana, usePrefabCamera: true),
        new("home_0707001", "UZ4FWNFKUOVTCGRBUHUAO5LZDM", "练习室 1", "ZZAAVSGHC66EPQ5A7XUOLGNSCQ",
            new("1921f1f7dc12540c3a17ebb3a6e85aedcc64e327182772b6d9a2095176490970", 758, 2043), 5200, Shis,
            hasAnimatedProp: true, staticKeyPath: "Model/BG/BgModel_0070/Directional Light"),
        new("home_0707001_01", "YJEPLPNQBSUHNDG5YI6ARQKYLE", "练习室 2", "S45KHJBKC6WJ4VFYC2RP7DSA74",
            new("1921f1f7dc12540c3a17ebb3a6e85aedcc64e327182772b6d9a2095176490970", 758, 2043), 5200, Shis,
            hasAnimatedProp: true),
        new("home_0707001_02", "GDA2S6LRCHTNMFMDGCX2BKXMQ4", "练习室 3", "XIP2OZGCNJBFSOXVQKHZ7VEGVQ",
            new("1921f1f7dc12540c3a17ebb3a6e85aedcc64e327182772b6d9a2095176490970", 758, 2043), 5200, Shis,
            hasAnimatedProp: true),
        new("home_0808001", "XK4W7VBUWXL5KTU67OA6NYI7WU", "会议室 · 开帘", "A6XY6GOCL7EQA3VPVVTDTZIQK4",
            new("0857d493ce5416dcda40e3cb56a10710c36637a0650c77b2ddb03671600dfa4f", 907, 2101), 3500, Cometik),
        new("home_0808001_01", "2X7637KZ52E52L5IFMZNRBNA3I", "会议室 · 闭帘", "PLN3UHRFEOKPTEV34KIOP64OYU",
            new("0857d493ce5416dcda40e3cb56a10710c36637a0650c77b2ddb03671600dfa4f", 907, 2101), 3500, Cometik),
    };
}
