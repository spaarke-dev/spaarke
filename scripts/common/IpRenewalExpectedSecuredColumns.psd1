# The IP columns only the application writes, one block per field-security target (spaarke-ip-module-r1 DEF-40, task 064). This file is the
# ONE list: scripts/Set-IpFieldSecurity.ps1 (through scripts/Set-DocumentPointerFieldSecurity.ps1) secures exactly the block of its -Target.
# It states the requirement. Applying a target is a separate live step per environment, each on the owner's go. The SpaarkeMaster source ships
# IpRightStatus (column security and profile rows), and none of the others yet; a managed import brings what the source ships.
#
# IpRenewalRow          the renewal period row, and the copy of its due date on the right (sprk_nextrenewaldate). sprk_rightid,
#                       sprk_designitemid and sprk_periodnumber can be secured only where the retired alternate key
#                       sprk_iprenewal_rightperiod does not exist (Dataverse does not allow column security on a key column).
# IpRenewalInstruction  the standing renewal instruction, on the right and on the family.
# IpRightStatus         the right's stage, lifecycle and closed reason, secured together in one run. In the SpaarkeMaster source. Everyone who can
#                       read a right reads them: -Verify asks that of every enabled user, not of the holders of the IP roles only.
# IpRightBaseDates      the right's two base dates: its filing date, and the date it entered the national or regional phase. A create takes them; after
#                       create they change only through the typed changes. Everyone who can read a right reads them: -Verify asks that of every
#                       enabled user, not of the holders of the IP roles only.
# IpRightTypeAndParent  the right's filing type and its parent. A create takes them; after create they change only through the typed key-field change. As
#                       with the base dates, everyone who can read a right reads them, and -Verify asks that of every enabled user.
# IpRightFamily         the right's family, and its stamp of that family. The family of a right changes only through its own route. As with the
#                       base dates, everyone who can read a right reads them, and -Verify asks that of every enabled user.
# IpRightLastChangedBy  the person whose change of the right the application wrote.
# OntologyWriterProfile not a target: the columns that the Ontology writer's own profile may write (Read and Update, no Create), granted by the
#                       run of the target that secures each. They are the columns of a non-routine close (IpStageChange.NonRoutineCloseColumns)
#                       that a target secures: a target that takes another of those columns adds it here too.
# NoTarget              columns the renewal period's Settled test reads that no target secures: reference data, which only Spaarke's seed
#                       writes. How it is protected is decided with the reference tables' admin route (DEF-40, IP requirements, row 4).
#
# IpRightStatus, IpRightBaseDates, IpRightTypeAndParent and IpRightFamily: when -Verify runs in an environment, and what it has to answer before and right after
# the first IP role is given, is in the help of scripts/Set-IpFieldSecurity.ps1 (WHEN).
#
# ComparedOnTheCallersRead: right columns that a change compares with the caller's own read. They stay readable to the caller, so no target
# secures them and -Verify names any of them that is secured in the environment. A column that a target takes leaves this list, in the change
# that makes the BFF compare it with the application's own read (the columns of IpRightBaseDates and of IpRightTypeAndParent).
#
# tests/Spaarke.ArchTests/IpFieldSecurityTargetsGuardTests.cs pins the blocks to the BFF's writer-only columns (RecordTableRules.Ip.cs), both
# ways, and to the SpaarkeMaster source. tests/Spaarke.ArchTests/IpRenewalSettledColumnsFieldSecurityGuardTests.cs keeps every column of
# IpRenewalDecisionRules.SettledColumns here.
@{
    IpRenewalRow             = @{
        sprk_iprenewal = @('sprk_decidedbyid', 'sprk_decidedon', 'sprk_decision', 'sprk_decisionactor', 'sprk_decisionreason', 'sprk_designitemid', 'sprk_duedate', 'sprk_graceperiodend', 'sprk_officetimezone', 'sprk_outcome', 'sprk_paidon', 'sprk_periodnumber', 'sprk_periodscovered', 'sprk_pipeline', 'sprk_rightid')
        sprk_ipright   = @('sprk_nextrenewaldate')
    }
    IpRenewalInstruction     = @{
        sprk_ipfamily = @('sprk_renewalinstruction', 'sprk_renewalinstructionfromperiod', 'sprk_renewalinstructionsetby', 'sprk_renewalinstructionseton', 'sprk_renewalscope', 'sprk_renewalservicestartdate')
        sprk_ipright  = @('sprk_renewalinstruction', 'sprk_renewalinstructionfromperiod', 'sprk_renewalinstructionsetby', 'sprk_renewalinstructionseton', 'sprk_renewalscope', 'sprk_renewalservicestartdate')
    }
    IpRightStatus            = @{
        sprk_ipright = @('sprk_closedreasonid', 'sprk_lifecycle', 'sprk_stageid')
    }
    IpRightBaseDates         = @{
        sprk_ipright = @('sprk_filingdate', 'sprk_nationalphaseentrydate')
    }
    IpRightTypeAndParent     = @{
        sprk_ipright = @('sprk_filingtypeid', 'sprk_parentrightid')
    }
    IpRightFamily            = @{
        sprk_ipright = @('sprk_familyid', 'sprk_regardingipfamily')
    }
    IpRightLastChangedBy     = @{
        sprk_ipright = @('sprk_keychangebyid')
    }
    OntologyWriterProfile    = @{
        sprk_ipright = @('sprk_closedreasonid', 'sprk_keychangebyid', 'sprk_lifecycle', 'sprk_stageid')
    }
    NoTarget                 = @{
        sprk_ipclosedreason_ref = @('sprk_code')
    }
    ComparedOnTheCallersRead = @('sprk_approvedbycontactid', 'sprk_approvedbyuserid', 'sprk_approvedtofileon', 'sprk_st27stage', 'sprk_st27state')
}
