using System;
using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    /// <summary>
    /// Gundog Revised character-sheet rules: the 8 abilities, 7 skill families with their base-modifier formulas,
    /// the 30 skills, the 8 classes (modifiers and 8 arts each) and the 10 common arts.
    /// Expedition fights read the sheet through <see cref="GundogFight"/>; the arts are described for the player
    /// but the fight does not apply them yet.
    /// </summary>
    public static class Gundog
    {
        public const int AbilityMin = 1;
        public const int AbilityMax = 10;
        public const int AbilityDefault = 5;
        public const int SkillLevelMax = 5;
        public const int SkillLevelPercent = 10;
        public const int CareerLines = 5;
        public const int MaxLineLength = 40;
        public const int MaxReward = 999;
        public const int MaxExperience = 9999;
        public const int MaxExtraArts = 74;

        /// <summary>Arts taken at creation: up to 3 from the main class, 2 from the sub class; common arts fill either.</summary>
        public const int CreationArts = 5;
        public const int CreationMainArts = 3;
        public const int CreationSubArts = 2;

        /// <summary>Rate lost on a class specialty skill by a character without that class.</summary>
        public const int SpecialtyPenalty = 50;

        /// <summary>The specialty penalty on the skill chosen for 《어프렌티스》.</summary>
        public const int ApprenticePenalty = 20;

        public const int DurabilityPerPoint = 3;
        public const int ToughnessDurability = 5;

        public const string Strength = "muscle";
        public const string Dexterity = "finesse";
        public const string Agility = "agility";
        public const string Intellect = "intellect";
        public const string Sense = "sense";
        public const string Charisma = "charm";
        public const string Build = "build";
        public const string Looks = "looks";

        public const string ApprenticeArt = "common-2";
        public const string ToughnessArt = "common-7";
        public const string AthleticsSkill = "athletics";

        /// <summary>The weapon a weapon art (《마스터즈》, 《페이버릿 웨폰》) names when it is bare hands.</summary>
        public const string UnarmedChoice = "unarmed";

        /// <summary>
        /// What a weapon art can name: one of the Tarkov weapon classes the rulebook fight knows, or bare hands.
        /// (Older sheets may hold free text from before; it simply never matches.)
        /// </summary>
        public static readonly IReadOnlyList<(string Id, string Name)> WeaponChoices = new[]
        {
            ("pistol", "권총"), ("smg", "기관단총"), ("assault-rifle", "돌격소총"), ("carbine", "카빈"),
            ("shotgun", "산탄총"), ("marksman", "지정사수소총"), ("bolt-action", "볼트액션 소총"),
            ("machine-gun", "기관총"), ("special", "특수화기"), (UnarmedChoice, "맨손(격투)"),
        };

        /// <summary>A weapon choice as the player reads it.</summary>
        public static string WeaponChoiceName(string choice) =>
            WeaponChoices.FirstOrDefault(entry => entry.Id == choice).Name ?? choice;

        public static readonly IReadOnlyList<GundogStat> Abilities = new[]
        {
            new GundogStat(Strength, "근력"),
            new GundogStat(Dexterity, "재주"),
            new GundogStat(Agility, "민첩"),
            new GundogStat(Intellect, "지력"),
            new GundogStat(Sense, "감각"),
            new GundogStat(Charisma, "매력"),
            new GundogStat(Build, "체격"),
            new GundogStat(Looks, "외견"),
        };

        /// <summary>Skill families, in the same order as each class's modifier row.</summary>
        public static readonly IReadOnlyList<GundogFamily> Families = new[]
        {
            Family("shooting", "사격계", (Strength, 1), (Dexterity, 1), (Intellect, 1), (Sense, 1)),
            Family("melee", "격투계", (Strength, 3), (Agility, 1)),
            Family("athletics", "운동계", (Agility, 3), (Strength, 1)),
            Family("perception", "지각계", (Sense, 3), (Intellect, 1)),
            Family("negotiation", "교섭계", (Charisma, 3), (Intellect, 1)),
            Family("education", "교양계", (Intellect, 3), (Charisma, 1)),
            Family("technique", "기술계", (Dexterity, 3), (Intellect, 1)),
        };

        public static readonly IReadOnlyList<GundogSkill> Skills = new[]
        {
            Skill("handgun", "핸드건", "shooting"),
            Skill("smg", "SMG", "shooting"),
            Skill("rifle", "라이플", "shooting"),
            Skill("heavy", "중화기", "shooting"),
            Skill("sniping", "저격", "shooting"),
            Skill("martial_arts", "격투", "melee"),
            Skill("weapon_combat", "무기전투", "melee"),
            Skill("throwing", "투척", "melee"),
            Skill("toughness", "강인함", "melee"),
            Skill(AthleticsSkill, "운동", "athletics"),
            Skill("urban_ops", "시가지행동", "athletics"),
            Skill("field_ops", "국지행동", "athletics"),
            Skill("awareness", "상황파악", "perception"),
            Skill("detect", "감지", "perception"),
            Skill("willpower", "정신력", "perception"),
            Skill("persuasion", "교섭술", "negotiation"),
            Skill("psychology", "심리학", "negotiation"),
            Skill("procurement", "조달", "negotiation"),
            Skill("tactics", "전술", "education"),
            Skill("info_processing", "정보처리", "education", "operator"),
            Skill("survival", "서바이벌", "education"),
            Skill("knowledge", "지식", "education"),
            Skill("language", "언어", "education"),
            Skill("art", "예술", "education"),
            Skill("sleight", "손감각", "technique"),
            Skill("mechanics", "메카닉", "technique", "mechanic"),
            Skill("explosives", "폭발물", "technique", "mechanic"),
            Skill("medicine", "의료", "technique", "medic"),
            Skill("comms", "통신", "technique", "operator"),
            Skill("piloting", "조종", "technique"),
        };

        public static readonly IReadOnlyList<GundogClass> Classes = new[]
        {
            Class("assault", "어설트", "ASSAULT",
                new[] { 30, 20, 15, 10, 10, 10, 10 }, new[] { 20, 15, 15, 10, 10, 10, 10 },
                Art("건 액션", "행동 체크", "행동과 별도로 [사격]을 한 번 더 한다."),
                Art("퀵 드로우", "전술 체크", "그 라운드 가장 먼저 행동하고 반드시 사격한다. 드로우 마이너스 없음."),
                Art("컴뱃 센스", "—", "행동 순서를 〈상황파악〉으로 정한다. 방어구의 〈상황파악〉 마이너스 10 감소."),
                Art("컴뱃 무브", "—", "행동 체크마다 간이행동을 하나 더 한다."),
                Art("슈어 샷", "굴림 전", "사격계(저격 제외) 성공률 +20%, 1라운드."),
                Art("스페이스 퍼셉션", "언제나", "〈상황파악〉 +20%, 1라운드."),
                Art("나인 라이브스", "대미지 굴림 전", "자신이 받는 관통D를 비관통D로 바꾼다."),
                Art("페이틀 샷", "굴림 후", "사격계(저격 제외) 달성치 +7. 20 이상이면 크리티컬.")),
            Class("operator", "오퍼레이터", "OPERATOR",
                new[] { 10, 10, 10, 10, 15, 30, 20 }, new[] { 10, 10, 10, 10, 10, 20, 20 },
                Art("어드바이스", "굴림 전", "다른 한 명의 지정 기능 +20%, 1라운드."),
                Art("워킹 매뉴얼", "굴림 전", "어떤 판정이든 〈지식〉으로 대신한다(레벨 가산 없음, 전문 -50% 없음)."),
                Art("일렉트로닉스", "굴림 전", "〈통신〉 +20%, 1라운드."),
                Art("컴퓨터 브레인", "굴림 후", "〈정보처리〉 달성치 +7. 20 이상이면 크리티컬."),
                Art("테크니컬 위저드", "굴림 후", "〈통신〉 달성치 +7. 20 이상이면 크리티컬."),
                Art("파운트 오브 널리지", "굴림 전", "〈지식〉〈언어〉〈조달〉 +20%, 1라운드."),
                Art("플로우 디텍션", "굴림 전", "대상 한 명의 지정 기능 -20%, 1라운드."),
                Art("매스매티컬 브레인", "굴림 전", "〈정보처리〉 +20%, 1라운드.")),
            Class("commander", "커맨더", "COMMANDER",
                new[] { 25, 10, 10, 10, 20, 20, 10 }, new[] { 20, 10, 10, 10, 15, 15, 10 },
                Art("아웃 제너럴", "굴림 후", "〈전술〉 달성치 +7. 20 이상이면 크리티컬."),
                Art("어택 포메이션", "전술 체크", "팀 전원의 명중 +10%, 1라운드."),
                Art("커버 포메이션", "전술 체크", "팀 전원을 노리는 공격의 명중 -10%, 1라운드."),
                Art("킬링 익스프레션", "굴림 후", "〈교섭술〉〈조달〉 달성치 +7. 20 이상이면 크리티컬."),
                Art("컨피던스", "굴림 전", "〈교섭술〉〈조달〉 +20%, 1라운드."),
                Art("택티컬 센스", "굴림 전", "〈전술〉 +20%, 1라운드."),
                Art("프론트 액션", "굴림 후", "아군의 펌블을 실패로, 또는 크리티컬을 일반 성공으로 바꾼다."),
                Art("펩 토크", "굴림 후", "아군이 실패한 판정을 다시 굴린다(펌블 제외).")),
            Class("scout", "스카우트", "SCOUT",
                new[] { 10, 10, 25, 20, 10, 15, 15 }, new[] { 10, 10, 20, 20, 10, 10, 10 },
                Art("어큐트 센스", "굴림 전", "〈감지〉 +20%, 1라운드."),
                Art("아크로바틱 피트", "굴림 전", "운동계 +20%, 1라운드."),
                Art("서바이벌 스킬", "굴림 전", "〈서바이벌〉〈손감각〉 +20%, 1라운드."),
                Art("식스 센스", "굴림 후", "〈감지〉 달성치 +7. 20 이상이면 크리티컬."),
                Art("님블 핑거", "굴림 후", "〈서바이벌〉〈손감각〉 달성치 +7. 20 이상이면 크리티컬."),
                Art("페더 풋", "굴림 후", "운동계 달성치 +7. 20 이상이면 크리티컬."),
                Art("풋 워크", "언제나", "이동 방법에 따른 성공률 마이너스를 무시한다, 1라운드."),
                Art("리플렉스", "언제나", "다음 행동을 잃지 않고 회피행동을 한다, 1라운드.")),
            Class("sniper", "스나이퍼", "SNIPER",
                new[] { 30, 10, 20, 15, 10, 10, 10 }, new[] { 20, 10, 15, 15, 10, 10, 10 },
                Art("샤프 슈터", "굴림 전", "〈라이플〉〈저격〉 +20%, 1라운드(슈어 샷과 중복 불가)."),
                Art("시리어스 운즈", "대미지 굴림 후", "라이플·저격 공격으로 생긴 대미지 패널티 2D9 -5."),
                Art("스톤 콜드", "굴림 후", "〈정신력〉 달성치 +7. 20 이상이면 크리티컬."),
                Art("트랭퀼리티", "굴림 전", "〈정신력〉 +20%, 1라운드."),
                Art("핀홀 샷", "대미지 굴림 전", "라이플·저격 공격에서 방어구 하나의 방어치를 0으로 본다."),
                Art("필드 크래프트", "굴림 전", "〈시가지행동〉〈국지행동〉 +20%, 1라운드."),
                Art("불스 아이", "굴림 전", "〈저격〉의 부위 공격 수정을 ±0으로 한다, 1라운드."),
                Art("원 샷 원 킬", "굴림 후", "사격계 달성치 +7. 20 이상이면 크리티컬.")),
            Class("medic", "메딕", "MEDIC",
                new[] { 10, 10, 10, 10, 20, 15, 30 }, new[] { 10, 10, 10, 10, 15, 15, 20 },
                Art("아스클레피오스", "굴림 후", "〈의료〉 달성치 +7. 20 이상이면 크리티컬."),
                Art("애널라이즈", "굴림 전", "〈교섭술〉〈심리학〉 +20%, 1라운드."),
                Art("카운터 플롯", "언제나", "다른 이의 성공한 판정을 다시 굴리게 한다(크리티컬 제외)."),
                Art("섬즈 업", "언제나", "다른 이가 이미 쓴 클래스 아츠 하나를 다시 쓸 수 있게 한다."),
                Art("퍼스트 에이드", "행동 체크", "한 번의 행동으로 의료행동 두 번. 전투 중 의료행동 허용."),
                Art("프로파일링", "굴림 후", "〈교섭술〉〈심리학〉 달성치 +7. 20 이상이면 크리티컬."),
                Art("메디컬 사이언스", "굴림 전", "〈의료〉 +20%, 1라운드."),
                Art("리바이브", "행동 체크", "사망한 대상이 치사 판정을 다시 한다. 성공하면 기절 상태로 살아난다.")),
            Class("mechanic", "메카닉", "MECHANIC",
                new[] { 10, 10, 10, 20, 10, 15, 30 }, new[] { 10, 10, 10, 15, 10, 15, 20 },
                Art("앤티도트", "굴림 후", "대상 판정의 달성치 -3."),
                Art("커스터마이즈", "굴림 후", "대상 판정의 달성치 +3."),
                Art("이베이시브 액션", "언제나", "자신이 모는 탈것을 노리는 공격 -20%, 탈것 회피 +20%, 1라운드."),
                Art("스턴트", "굴림 후", "〈조종〉 달성치 +7. 20 이상이면 크리티컬."),
                Art("데프트 핑거", "굴림 전", "〈메카닉〉〈폭발물〉 +20%, 1라운드."),
                Art("드라이빙 테크닉", "굴림 전", "〈조종〉 +20%, 1라운드."),
                Art("브릿지 오브 골드", "굴림 전", "제한지형을 일반지형으로 본다, 1라운드."),
                Art("룰 오브 섬", "굴림 후", "〈메카닉〉〈폭발물〉 달성치 +7. 20 이상이면 크리티컬.")),
            Class("grappler", "그래플러", "GRAPPLER",
                new[] { 10, 30, 20, 15, 10, 10, 10 }, new[] { 10, 20, 15, 15, 10, 10, 10 },
                Art("알카난", "행동 체크", "행동과 별도로 [격투]를 한 번 더 한다."),
                Art("거합술", "전술 체크", "그 라운드 가장 먼저 행동하고 반드시 격투한다. 드로우 마이너스 없음."),
                Art("스러스트 앤 패리", "언제나", "다음 행동을 잃지 않고 격투 공격을 회피한다, 1라운드."),
                Art("녹 다운", "대미지 굴림 전", "근접무기 공격의 대미지 대신 〈강인함〉 판정: 실패 기절, 성공 몽롱함."),
                Art("피니시 블로우", "굴림 후", "격투계(강인함 제외) 달성치 +7. 20 이상이면 크리티컬."),
                Art("파 시어", "언제나", "자신을 노리는 공격 -20%, 자신의 회피 +20%, 1라운드."),
                Art("마샬 아츠", "굴림 전", "격투계(강인함 제외) +20%, 1라운드."),
                Art("마스터즈", "—", "지정한 무기(격투는 타·투·극 각각)의 비관통D·관통D +1D6. 다른 무기로 여러 번 습득 가능.",
                    GundogArtChoice.Weapon)),
        };

        /// <summary>Common arts: anyone may take them, in place of a main-class or sub-class pick.</summary>
        public static readonly IReadOnlyList<GundogArt> CommonArts = new[]
        {
            Common(1, "아다만시", "언제나", "기절·몽롱함에서 회복한다(내구력 0 이하의 기절은 불가)."),
            Common(2, "어프렌티스", "—", "지정한 클래스 전문 기능 하나의 -50%가 -20%가 된다.", GundogArtChoice.SpecialtySkill),
            Common(3, "엔돌핀", "언제나", "1라운드 동안 컨디션에 의한 성공률 마이너스를 모두 없앤다."),
            Common(4, "오프 핸드 트레이닝", "—", "주로 쓰지 않는 손을 써도 마이너스가 없다."),
            Common(5, "캐퍼시티 업", "—", "CP틀이 1행 1열 늘어난다. 한 번만 습득 가능.", once: true),
            Common(6, "샷 버스트", "—", "연사만 되는 총으로 점사·2점사를 할 수 있다."),
            Common(7, "터프니스", "—", "내구력 +5."),
            Common(8, "네트워크", "언제나", "이번 미션 동안 커넥션 하나를 얻는다."),
            Common(9, "페이버릿 웨폰", "굴림 후", "지정한 무기로 한 성공 판정을 다시 굴린다.", GundogArtChoice.Weapon),
            Common(10, "미들 네임", "굴림 전", "지정한 기능 하나에 +10%, 1라운드.", GundogArtChoice.Skill),
        };

        public static IEnumerable<GundogArt> AllArts => Classes.SelectMany(entry => entry.Arts).Concat(CommonArts);

        public static GundogClass FindClass(string classId) =>
            Classes.FirstOrDefault(entry => entry.ClassId == classId);

        public static GundogArt FindArt(string artId) => AllArts.FirstOrDefault(art => art.ArtId == artId);

        public static GundogSkill FindSkill(string skillId) => Skills.FirstOrDefault(skill => skill.SkillId == skillId);

        public static GundogFamily FindFamily(string familyId) =>
            Families.FirstOrDefault(family => family.FamilyId == familyId);

        public static string AbilityName(string abilityId) =>
            Abilities.FirstOrDefault(stat => stat.StatId == abilityId)?.Name ?? abilityId;

        /// <summary>The 체격 band allowed by 근력 (book p.094): 근력 ± 2, inside 1-10.</summary>
        public static (int Min, int Max) BuildRange(int strength) =>
            (Math.Max(AbilityMin, strength - 2), Math.Min(AbilityMax, strength + 2));

        private static GundogFamily Family(string id, string name, params (string Ability, int Weight)[] formula) =>
            new GundogFamily(id, name, formula);

        private static GundogSkill Skill(string id, string name, string family, string specialtyClass = "") =>
            new GundogSkill(id, name, family, specialtyClass);

        private static GundogClass Class(string id, string name, string english, int[] main, int[] sub,
            params Func<string, int, GundogArt>[] arts) =>
            new GundogClass(id, name, english, main, sub,
                arts.Select((make, index) => make(id, index + 1)).ToList());

        private static Func<string, int, GundogArt> Art(string name, string timing, string summary,
            GundogArtChoice choice = GundogArtChoice.None) =>
            (classId, number) => new GundogArt($"{classId}-{number}", name, classId, timing, summary, choice, false);

        private static GundogArt Common(int number, string name, string timing, string summary,
            GundogArtChoice choice = GundogArtChoice.None, bool once = false) =>
            new GundogArt($"common-{number}", name, "", timing, summary, choice, once);
    }

    public sealed class GundogStat
    {
        public GundogStat(string statId, string name)
        {
            StatId = statId;
            Name = name;
        }

        public string StatId { get; }
        public string Name { get; }
    }

    /// <summary>A skill family: its class-modifier slot and its base-modifier formula (sum of ability × weight).</summary>
    public sealed class GundogFamily
    {
        public GundogFamily(string familyId, string name, IReadOnlyList<(string Ability, int Weight)> formula)
        {
            FamilyId = familyId;
            Name = name;
            Formula = formula.ToList();
        }

        public string FamilyId { get; }
        public string Name { get; }
        public IReadOnlyList<(string Ability, int Weight)> Formula { get; }
    }

    public sealed class GundogSkill
    {
        public GundogSkill(string skillId, string name, string familyId, string specialtyClass)
        {
            SkillId = skillId;
            Name = name;
            FamilyId = familyId;
            SpecialtyClass = specialtyClass ?? "";
        }

        public string SkillId { get; }
        public string Name { get; }
        public string FamilyId { get; }

        /// <summary>The class this is a specialty skill of, or empty.</summary>
        public string SpecialtyClass { get; }

        public bool IsSpecialty => SpecialtyClass.Length > 0;
    }

    /// <summary>What an art asks the player to designate when it is taken.</summary>
    public enum GundogArtChoice
    {
        None,
        Skill,
        SpecialtySkill,
        Weapon,
    }

    public sealed class GundogArt
    {
        public GundogArt(string artId, string name, string classId, string timing, string summary,
            GundogArtChoice choice, bool once)
        {
            ArtId = artId;
            Name = name;
            ClassId = classId ?? "";
            Timing = timing;
            Summary = summary;
            Choice = choice;
            Once = once;
        }

        public string ArtId { get; }
        public string Name { get; }

        /// <summary>The owning class, or empty for a common art.</summary>
        public string ClassId { get; }

        public bool IsCommon => ClassId.Length == 0;
        public string Timing { get; }
        public string Summary { get; }
        public GundogArtChoice Choice { get; }

        /// <summary>May be taken only once, even with a different choice.</summary>
        public bool Once { get; }
    }

    /// <summary>One art on a sheet, with what it designates (a skill id or a weapon name) when it asks for one.</summary>
    public sealed class GundogArtPick
    {
        public GundogArtPick(string artId, string choice = "")
        {
            ArtId = artId ?? "";
            Choice = choice ?? "";
        }

        public string ArtId { get; }
        public string Choice { get; }

        /// <summary>"art" or "art:choice" - how a pick is recorded as used on an expedition.</summary>
        public string Key => Choice.Length == 0 ? ArtId : ArtId + ":" + Choice;

        public override bool Equals(object obj) =>
            obj is GundogArtPick other && other.ArtId == ArtId && other.Choice == Choice;

        public override int GetHashCode() => (ArtId + "\n" + Choice).GetHashCode();
    }

    public sealed class GundogClass
    {
        public GundogClass(string classId, string name, string english, IReadOnlyList<int> mainModifiers,
            IReadOnlyList<int> subModifiers, IReadOnlyList<GundogArt> arts)
        {
            if (mainModifiers == null || mainModifiers.Count != Gundog.Families.Count
                || subModifiers == null || subModifiers.Count != Gundog.Families.Count)
            {
                throw new ValidationException("A class needs one modifier per skill family.");
            }

            ClassId = classId;
            Name = name;
            English = english;
            MainModifiers = mainModifiers.ToList();
            SubModifiers = subModifiers.ToList();
            Arts = arts.ToList();
        }

        public string ClassId { get; }
        public string Name { get; }
        public string English { get; }
        public IReadOnlyList<int> MainModifiers { get; }
        public IReadOnlyList<int> SubModifiers { get; }
        public IReadOnlyList<GundogArt> Arts { get; }
    }

    /// <summary>
    /// The Gundog sheet stored on a character. Skill values, durability and movement are derived from it the way
    /// the book does: skill = main-class modifier + sub-class modifier + family base modifier + 10 × level.
    /// Older saves have a blank sheet: no class, every ability at 5, no skill levels.
    /// </summary>
    public sealed class GundogSheet
    {
        public GundogSheet(IReadOnlyDictionary<string, int> abilities, string mainClass, string subClass,
            IEnumerable<GundogArtPick> arts, IReadOnlyDictionary<string, int> skillLevels,
            IReadOnlyList<string> career, int rewardPoints, string rank, string language, string occupation,
            string era, int experience = 0, int extraArts = 0)
        {
            Experience = Validate.Integer(experience, "Experience", 0, Gundog.MaxExperience);
            ExtraArts = Validate.Integer(extraArts, "Arts learned with experience", 0, Gundog.MaxExtraArts);
            Abilities = CheckAbilities(abilities);
            MainClass = mainClass ?? "";
            SubClass = subClass ?? "";
            var chosen = (arts ?? Enumerable.Empty<GundogArtPick>()).ToList();
            var hasClass = MainClass.Length > 0 || SubClass.Length > 0;
            if (hasClass && (Gundog.FindClass(MainClass) == null || Gundog.FindClass(SubClass) == null))
            {
                throw new ValidationException("Choose both a main class and a sub class.");
            }

            if (!hasClass && chosen.Count > 0)
            {
                throw new ValidationException("Choose both a main class and a sub class.");
            }

            SkillLevels = CheckSkillLevels(skillLevels);
            Arts = CheckArts(chosen);
            if (career == null || career.Count != Gundog.CareerLines)
            {
                throw new ValidationException($"Career needs exactly {Gundog.CareerLines} lines.");
            }

            Career = career.Select(line => Validate.Text(line ?? "", "Career", Gundog.MaxLineLength, allowEmpty: true)).ToList();
            RewardPoints = Validate.Integer(rewardPoints, "Reward points", 0, Gundog.MaxReward);
            Rank = Validate.Text(rank ?? "", "Rank", Gundog.MaxLineLength, allowEmpty: true);
            Language = Validate.Text(language ?? "", "Language", Gundog.MaxLineLength, allowEmpty: true);
            Occupation = Validate.Text(occupation ?? "", "Occupation", Gundog.MaxLineLength, allowEmpty: true);
            Era = Validate.Text(era ?? "", "Era", Gundog.MaxLineLength, allowEmpty: true);
        }

        public IReadOnlyDictionary<string, int> Abilities { get; }
        public string MainClass { get; }
        public string SubClass { get; }
        public IReadOnlyList<GundogArtPick> Arts { get; }

        /// <summary>Level 0-5 for every one of the 30 skills.</summary>
        public IReadOnlyDictionary<string, int> SkillLevels { get; }

        public IReadOnlyList<string> Career { get; }
        public int RewardPoints { get; }
        public string Rank { get; }
        public string Language { get; }
        public string Occupation { get; }
        public string Era { get; }

        /// <summary>Unspent XP (rulebook p192). Earned on expeditions, spent through <see cref="GundogGrowth"/>.</summary>
        public int Experience { get; }

        /// <summary>Arts bought with XP: each one allows one art past the 3 + 2 taken at creation, from any class or common.</summary>
        public int ExtraArts { get; }

        /// <summary>How many arts the sheet may hold: the 5 from creation plus those bought with XP.</summary>
        public int ArtLimit => Gundog.CreationArts + ExtraArts;

        public bool HasClass => MainClass.Length > 0;

        /// <summary>A copy with some parts replaced; anything left out is kept. Validated like a new sheet.</summary>
        public GundogSheet With(IReadOnlyDictionary<string, int> abilities = null,
            IReadOnlyDictionary<string, int> skillLevels = null, IEnumerable<GundogArtPick> arts = null,
            int? experience = null, int? extraArts = null) =>
            new GundogSheet(abilities ?? Abilities, MainClass, SubClass, arts ?? Arts, skillLevels ?? SkillLevels,
                Career, RewardPoints, Rank, Language, Occupation, Era, experience ?? Experience, extraArts ?? ExtraArts);

        public static GundogSheet Blank { get; } = new GundogSheet(
            Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => Gundog.AbilityDefault),
            "", "", null, null, Enumerable.Repeat("", Gundog.CareerLines).ToList(), 0, "", "", "", "");

        /// <summary>내구력 = (근력 + 체격) × 3, +5 for each 《터프니스》.</summary>
        public int Durability =>
            (Abilities[Gundog.Strength] + Abilities[Gundog.Build]) * Gundog.DurabilityPerPoint
            + Arts.Count(pick => pick.ArtId == Gundog.ToughnessArt) * Gundog.ToughnessDurability;

        /// <summary>이동력 = 민첩 + 〈운동〉 level.</summary>
        public int Movement => Abilities[Gundog.Agility] + SkillLevels[Gundog.AthleticsSkill];

        /// <summary>Main-class modifier plus sub-class modifier, per skill family. Zero when the sheet has no class.</summary>
        public IReadOnlyDictionary<string, int> ClassModifiers()
        {
            var result = Gundog.Families.ToDictionary(family => family.FamilyId, family => 0);
            if (!HasClass)
            {
                return result;
            }

            var main = Gundog.FindClass(MainClass);
            var sub = Gundog.FindClass(SubClass);
            for (var index = 0; index < Gundog.Families.Count; index++)
            {
                result[Gundog.Families[index].FamilyId] = main.MainModifiers[index] + sub.SubModifiers[index];
            }

            return result;
        }

        /// <summary>The family's 기초수정: its abilities times their weights.</summary>
        public int BaseModifier(string familyId) =>
            Gundog.FindFamily(familyId).Formula.Sum(term => Abilities[term.Ability] * term.Weight);

        /// <summary>The rate an unlearned skill of the family rolls at: class modifiers + base modifier.</summary>
        public int BasePercent(string familyId) => ClassModifiers()[familyId] + BaseModifier(familyId);

        /// <summary>
        /// Highest level a skill may reach: 5, or the lowest ability in its family's formula when that is below 5.
        /// </summary>
        public int SkillLevelCap(string skillId) => LevelCap(Abilities, Gundog.FindSkill(skillId));

        /// <summary>The rate lost on this skill as a specialty of a class the sheet does not have (0 otherwise).</summary>
        public int SpecialtyPenalty(string skillId)
        {
            var skill = Gundog.FindSkill(skillId);
            if (!skill.IsSpecialty || MainClass == skill.SpecialtyClass || SubClass == skill.SpecialtyClass)
            {
                return 0;
            }

            var apprentice = Arts.Any(pick => pick.ArtId == Gundog.ApprenticeArt && pick.Choice == skillId);
            return apprentice ? Gundog.ApprenticePenalty : Gundog.SpecialtyPenalty;
        }

        /// <summary>The skill's success rate: base percent + 10 × level − any specialty penalty.</summary>
        public int SkillValue(string skillId)
        {
            var skill = Gundog.FindSkill(skillId) ?? throw new ValidationException("Unknown skill: " + skillId);
            return BasePercent(skill.FamilyId) + Gundog.SkillLevelPercent * SkillLevels[skillId]
                - SpecialtyPenalty(skillId);
        }

        /// <summary>How many of the arts count toward the main class, the sub class, and the common arts.</summary>
        public (int Main, int Sub, int Common) ArtSlots() => CountSlots(Arts);

        internal static int LevelCap(IReadOnlyDictionary<string, int> abilities, GundogSkill skill)
        {
            var lowest = Gundog.FindFamily(skill.FamilyId).Formula.Min(term => abilities[term.Ability]);
            return Math.Min(Gundog.SkillLevelMax, lowest);
        }

        private (int Main, int Sub, int Common) CountSlots(IEnumerable<GundogArtPick> arts)
        {
            int main = 0, sub = 0, common = 0;
            foreach (var pick in arts)
            {
                var art = Gundog.FindArt(pick.ArtId);
                if (art.IsCommon)
                {
                    common++;
                }
                else if (art.ClassId == MainClass)
                {
                    main++;
                }
                else
                {
                    sub++;
                }
            }

            return (main, sub, common);
        }

        private IReadOnlyList<GundogArtPick> CheckArts(List<GundogArtPick> chosen)
        {
            var seen = new HashSet<GundogArtPick>();
            foreach (var pick in chosen)
            {
                var art = Gundog.FindArt(pick.ArtId) ?? throw new ValidationException("Unknown class art: " + pick.ArtId);
                if (!art.IsCommon && art.ClassId != MainClass && art.ClassId != SubClass)
                {
                    throw new ValidationException("That class art does not belong to the chosen classes.");
                }

                CheckChoice(art, pick.Choice);
                if (!seen.Add(pick) || (art.Once && chosen.Count(other => other.ArtId == art.ArtId) > 1))
                {
                    throw new ValidationException($"《{art.Name}》 is already taken" +
                        (art.Choice == GundogArtChoice.None || art.Once ? "." : " for that choice."));
                }
            }

            if (chosen.Count > ArtLimit)
            {
                throw new ValidationException(ExtraArts == 0
                    ? $"A new character takes at most {Gundog.CreationArts} arts."
                    : $"At most {ArtLimit} arts: {Gundog.CreationArts} from creation and {ExtraArts} learned with XP.");
            }

            // Arts past the 3 main + 2 sub split must each be paid for with an XP-learned slot.
            var slots = CountSlots(chosen);
            var overSplit = MainClass == SubClass
                ? 0
                : Math.Max(0, slots.Main - Gundog.CreationMainArts) + Math.Max(0, slots.Sub - Gundog.CreationSubArts);
            if (overSplit > ExtraArts)
            {
                throw new ValidationException(
                    $"Take at most {Gundog.CreationMainArts} main-class arts and {Gundog.CreationSubArts} sub-class arts" +
                    (ExtraArts > 0 ? $", plus {ExtraArts} learned with XP." : "."));
            }

            return chosen;
        }

        private static void CheckChoice(GundogArt art, string choice)
        {
            switch (art.Choice)
            {
                case GundogArtChoice.None:
                    if (choice.Length > 0)
                    {
                        throw new ValidationException($"《{art.Name}》 does not designate anything.");
                    }

                    break;
                case GundogArtChoice.Skill:
                    if (Gundog.FindSkill(choice) == null)
                    {
                        throw new ValidationException($"《{art.Name}》 needs a skill.");
                    }

                    break;
                case GundogArtChoice.SpecialtySkill:
                    if (Gundog.FindSkill(choice)?.IsSpecialty != true)
                    {
                        throw new ValidationException($"《{art.Name}》 needs a class specialty skill.");
                    }

                    break;
                case GundogArtChoice.Weapon:
                    Validate.Text(choice, $"《{art.Name}》 weapon", Gundog.MaxLineLength);
                    break;
            }
        }

        private IReadOnlyDictionary<string, int> CheckSkillLevels(IReadOnlyDictionary<string, int> levels)
        {
            levels = levels ?? new Dictionary<string, int>();
            foreach (var key in levels.Keys)
            {
                if (Gundog.FindSkill(key) == null)
                {
                    throw new ValidationException("Unknown skill: " + key);
                }
            }

            return Gundog.Skills.ToDictionary(skill => skill.SkillId, skill =>
            {
                var level = levels.TryGetValue(skill.SkillId, out var value) ? value : 0;
                var cap = LevelCap(Abilities, skill);
                if (level < 0 || level > cap)
                {
                    throw new ValidationException($"〈{skill.Name}〉 level must be 0-{cap}.");
                }

                return level;
            });
        }

        private static IReadOnlyDictionary<string, int> CheckAbilities(IReadOnlyDictionary<string, int> abilities)
        {
            var expected = Gundog.Abilities.Select(stat => stat.StatId);
            if (abilities == null || !new HashSet<string>(abilities.Keys).SetEquals(expected))
            {
                throw new ValidationException("Gundog abilities must be: " + string.Join(", ", expected) + ".");
            }

            var result = Gundog.Abilities.ToDictionary(stat => stat.StatId,
                stat => Validate.Integer(abilities[stat.StatId], stat.Name, Gundog.AbilityMin, Gundog.AbilityMax));
            var band = Gundog.BuildRange(result[Gundog.Strength]);
            if (result[Gundog.Build] < band.Min || result[Gundog.Build] > band.Max)
            {
                throw new ValidationException($"체격 must be {band.Min}-{band.Max} with 근력 {result[Gundog.Strength]}.");
            }

            return result;
        }
    }
}
