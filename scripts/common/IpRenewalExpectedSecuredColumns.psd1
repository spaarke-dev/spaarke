# Renewal columns to be field-secured (spaarke-ip-module-r1 task 064): every column the renewal period's Settled test reads (uac-r2
# ruling on PeriodStanding, switch-on condition 2), and the further columns uac-r2 has ruled secured: sprk_iprenewal.sprk_periodscovered,
# sprk_rightid, sprk_designitemid and sprk_periodnumber (the classification lists them as columns that can only keep a period Open; they are
# secured as well) and the six standing-instruction columns.
# This file states the requirement: each column below is to be field-secured in an environment before the rules engine's renewal switch is
# turned on there. Applying field security is a separate live step that needs the owner's go.
#
# This is not the whole field-security work. The rest (DEF-40 and the task 064c list) is in the project notes.
# Securing sprk_ipright.sprk_lifecycle and sprk_closedreasonid requires the IP stage change to check the caller's field access first
# (tests/Spaarke.ArchTests/IpStageChangeFieldSecurityGuardTests.cs).
#
# tests/Spaarke.ArchTests/IpRenewalSettledColumnsFieldSecurityGuardTests.cs keeps every column of IpRenewalDecisionRules.SettledColumns (equal to
# what the Settled test reads) and every further column above in this list.
@{
    # sprk_rightid, sprk_designitemid and sprk_periodnumber are the columns of the alternate key sprk_iprenewal_rightperiod. They can be secured
    # only after that key is removed (Dataverse does not allow column security on a key column); removing it is a separate change.
    sprk_iprenewal          = @('sprk_decision', 'sprk_decisionactor', 'sprk_designitemid', 'sprk_outcome', 'sprk_periodnumber', 'sprk_periodscovered', 'sprk_pipeline', 'sprk_rightid')
    sprk_ipright            = @('sprk_closedreasonid', 'sprk_lifecycle', 'sprk_renewalinstruction', 'sprk_renewalinstructionfromperiod', 'sprk_renewalinstructionsetby', 'sprk_renewalinstructionseton', 'sprk_renewalscope', 'sprk_renewalservicestartdate')
    sprk_ipfamily           = @('sprk_renewalinstruction', 'sprk_renewalinstructionfromperiod', 'sprk_renewalinstructionsetby', 'sprk_renewalinstructionseton', 'sprk_renewalscope', 'sprk_renewalservicestartdate')
    sprk_ipclosedreason_ref = @('sprk_code')
}
