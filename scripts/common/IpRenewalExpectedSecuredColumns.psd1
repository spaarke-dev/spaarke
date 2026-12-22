# The columns the renewal period's Settled test reads (spaarke-ip-module-r1 task 064; uac-r2 ruling on PeriodStanding, switch-on condition 2).
# This file states the requirement: each column below is to be field-secured in an environment before the rules engine's renewal switch is
# turned on there. Applying field security is a separate live step that needs the owner's go.
#
# This is only the Settled test's part of the field-security work. The rest (DEF-40 and the task 064c list) is in the project notes.
# Securing sprk_ipright.sprk_lifecycle and sprk_closedreasonid requires the IP stage change to check the caller's field access first
# (tests/Spaarke.ArchTests/IpStageChangeFieldSecurityGuardTests.cs).
#
# Kept equal to IpRenewalDecisionRules.SettledColumns, which is kept equal to what the Settled test reads, by
# tests/Spaarke.ArchTests/IpRenewalSettledColumnsFieldSecurityGuardTests.cs.
@{
    sprk_iprenewal          = @('sprk_decision', 'sprk_decisionactor', 'sprk_outcome', 'sprk_pipeline')
    sprk_ipright            = @('sprk_closedreasonid', 'sprk_lifecycle')
    sprk_ipclosedreason_ref = @('sprk_code')
}
