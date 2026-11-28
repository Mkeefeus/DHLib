namespace Dishonored.Modding;

/// <summary>Missions that <see cref="Missions.StartAsync"/> can start. The value is the game's mission number.</summary>
public enum Mission
{
    /// <summary>Mission 0: Dishonored (Coldridge Prison).</summary>
    Prison = 0,

    /// <summary>Mission 1: High Overseer Campbell.</summary>
    Overseer = 1,

    /// <summary>Mission 2: House of Pleasure (the Golden Cat).</summary>
    GoldenCat = 2,

    /// <summary>Mission 3: The Royal Physician (Kaldwin's Bridge).</summary>
    Bridge = 3,

    /// <summary>Mission 4: Lady Boyle's Last Party.</summary>
    Boyle = 4,

    /// <summary>Mission 5: Return to the Tower.</summary>
    TowerReturn = 5,

    /// <summary>Mission 6: The Flooded District.</summary>
    FloodedDistrict = 6,

    /// <summary>Mission 7: The Loyalists (the assault on the Hound Pits pub).</summary>
    PubAssault = 7,

    /// <summary>Mission 8: The Light at the End (Kingsparrow Island).</summary>
    Lighthouse = 8,
}

/// <summary>What the game needs to know to replay one mission. Values come from the game's level scripts.</summary>
internal sealed record MissionDefinition(
    Mission Mission,
    string StartEventNode,        // the game's own "travel from the hub to this mission" event
    string FirstLevel,
    string OwnFlagSet,
    string[] DialoguePackages,    // prefixes of the mission's dialogue trees
    string[] ObjectivePrefixes,   // must match the templates in Data/objective_start_states.json
    string[] ReplayDiscardKeys,   // stale state the base game leaves behind; needed for every replay
    string[] AllLevelKeys,        // everything, for restarting after abandoning the mission
    string? AlternateFirstLevel = null,  // Mission 8 loads one of two maps, depending on the running chaos
    bool StartNodeIsInput = false)       // true: the node after the previous mission's stats screen, which skips that screen
{
    public static MissionDefinition For(Mission mission) =>
        All.TryGetValue(mission, out var definition)
            ? definition
            : throw new ArgumentOutOfRangeException(nameof(mission), mission, "this mission is not supported");

    private static readonly Dictionary<Mission, MissionDefinition> All = new[]
    {
        new MissionDefinition(Mission.Overseer, "SeqEvent_RemoteEvent_91", "L_Streets1_P", "SF_Overseer",
            ["L_Streets1", "L_Distillery_", "L_Galvani1_Strt1", "L_Ovrsr"],
            ["Ovrsr_Objectives.", "Streets_Objectives.STREETS1."],
            ["galvani"],
            ["L_Streets1_P", "L_Ovrsr_P", "L_Ovrsr_Back_P", "L_Ovrsr_Kennel_P", "L_Distillery_P", "galvani", "L_Galvani1_Strt1_Scripts"]),

        new MissionDefinition(Mission.GoldenCat, "SeqEvent_RemoteEvent_29", "L_Streets2_P", "SF_Brothel",
            ["L_Streets2", "L_Distillery2", "L_Galvani1_Strt2", "L_Galvani2", "L_ArtDealer", "L_Brothel"],
            ["Brothel_Objectives.", "Streets_Objectives.STREETS2."],
            [],  // galvani is kept: the base game carries Mission 1's changes into Mission 2
            ["L_Streets2_P", "L_Brothel_P", "L_Distillery2_P", "galvani", "L_Galvani1_Strt2_Scripts", "L_ArtDealer_P"]),

        new MissionDefinition(Mission.Bridge, "SeqEvent_RemoteEvent_18", "L_Bridge_Part1a_P", "SF_Bridge",
            ["L_Bridge"],
            ["Bridge_Objectives."],
            [],
            ["L_Bridge_Part1a_P", "L_Bridge_Part1b_P", "L_Bridge_Part1c_P", "L_Bridge_Part2_P"]),

        new MissionDefinition(Mission.Boyle, "SeqEvent_RemoteEvent_19", "L_Boyle_Ext_P", "SF_LadyBoyle",
            ["L_Boyle"],
            ["Boyle_Objectives."],
            [],
            ["L_Boyle_Ext_P", "L_Boyle_Int_P"]),

        new MissionDefinition(Mission.TowerReturn, "SeqEvent_RemoteEvent_22", "L_TowerRtrn_Yard_P", "SF_TowerReturn",
            ["L_TowerRtrn"],
            ["Tower_Objectives.Tower_"],
            ["L_TowerRtrn_Int_P", "L_TowerRtrn_Yard_P"],  // the end chain's discard uses outdated names
            ["L_TowerRtrn_Yard_P", "L_TowerRtrn_Int_P"]),

        new MissionDefinition(Mission.FloodedDistrict, "SeqEvent_RemoteEvent_26", "L_Flooded_FIntro_P", "SF_FloodedDistrict",
            ["L_Flooded", "L_Streetsewer"],
            ["Flooded_Objectives.", "Streets_Objectives.STREETS3."],
            [],
            ["L_Flooded_FIntro_P", "L_Flooded_FStreets_P", "L_Flooded_FRefinery_P", "L_Flooded_FAssassins_P", "L_Flooded_FGate_P", "L_Streetsewer_P"]),

        new MissionDefinition(Mission.Prison, "SeqEvent_RemoteEvent_83", "L_Prison_P", "SF_Prison",
            ["L_Prison", "L_PrsnSewer"],
            ["Prison_Objectives."],
            [],
            ["L_Prison_P", "L_PrsnSewer_P"]),

        new MissionDefinition(Mission.PubAssault, "fromStreetSewer_toHub7.DisSeqAct_MissionStatsTracking_2", "L_Pub_Assault_P", "SF_Loyalists",
            ["L_Pub_FromFlooded"],
            ["Pub_Objectives.Pub07"],
            [],
            ["L_Pub_Assault_P"],
            StartNodeIsInput: true),

        new MissionDefinition(Mission.Lighthouse, "fromHub7_toLighthouseIsland.DisSeqAct_MissionStatsTracking_4", "L_Isl_LowChaos_P", "SF_Lighthouse",
            ["L_Isl", "L_LightH"],
            ["Lighthouse_Objectives."],
            [],
            ["L_Isl_LowChaos_P", "L_Isl_HighChaos_P", "L_LightH_LowChaos_P", "L_LightH_HighChaos_P"],
            AlternateFirstLevel: "L_Isl_HighChaos_P",
            StartNodeIsInput: true),
    }.ToDictionary(definition => definition.Mission);
}
