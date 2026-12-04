@{
    # Etap 12: reguły domyślne PSScriptAnalyzer + zgodność z PowerShell 7 na Windows (decyzja właściciela: bez 5.1).
    Severity     = @('Error', 'Warning', 'Information')
    ExcludeRules = @(
        # Skrypty instalacyjne są interaktywne i celowo piszą komunikaty na konsolę.
        'PSAvoidUsingWriteHost',
        # BOM potrzebny tylko Windows PowerShell 5.1; PowerShell 7 czyta UTF-8 bez BOM.
        'PSUseBOMForUnicodeEncodedFile'
    )
    Rules        = @{
        PSUseCompatibleSyntax   = @{
            Enable         = $true
            TargetVersions = @('7.0')
        }
        # Polecenia, parametry i typy dostępne w PowerShell 7 na Windows (Server 2019).
        PSUseCompatibleCommands = @{
            Enable         = $true
            TargetProfiles = @(
                'win-8_x64_10.0.17763.0_7.0.0_x64_3.1.2_core'
            )
        }
        PSUseCompatibleTypes    = @{
            Enable         = $true
            TargetProfiles = @(
                'win-8_x64_10.0.17763.0_7.0.0_x64_3.1.2_core'
            )
        }
    }
}
