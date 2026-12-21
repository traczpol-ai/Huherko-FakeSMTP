#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
# Tests of the diagnostics export: anonymisation, range handling, memory-drop detection and an end-to-end run against a mock API.
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', '', Justification = 'Variables from BeforeAll are used in It blocks (Pester).')]
param()

BeforeAll {
    $script:Dir = Split-Path -Path $PSScriptRoot -Parent
    Import-Module (Join-Path $script:Dir 'FakeSmtpDiagnostics.psm1') -Force
}

Describe 'Protect-Text' {
    BeforeEach { Initialize-Anonymizer -PseudonymKey 'k1' }

    It 'replaces e-mail addresses consistently' {
        $a = Protect-Text 'from alice@example.com to bob@example.com'
        $b = Protect-Text 'alice@example.com again'
        $a | Should -Not -Match 'alice|bob|example'
        ($a -split ' ')[1] | Should -Match '^email-[0-9a-f]{8}$'
        $b | Should -Match ('^' + [regex]::Escape(($a -split ' ')[1]))
    }
    It 'is case-insensitive for the same value' {
        (Protect-Text 'Alice@Example.com') | Should -Be (Protect-Text 'alice@example.com')
    }
    It 'replaces IPv4, IPv6 and MAC addresses and URLs, keeps ports out of the address label' {
        $t = Protect-Text 'client 10.20.30.40:2525 ::1 2001:db8::1 aa:bb:cc:dd:ee:ff https://srv.example.org:5443/api/x?y=1'
        $t | Should -Not -Match '10\.20\.30\.40|2001:db8|aa:bb:cc|srv\.example|/api/x'
        $t | Should -Match 'ip-[0-9a-f]{8}:2525'
        $t | Should -Match 'url-[0-9a-f]{8}'
    }
    It 'keeps version numbers and invalid dotted numbers' {
        Protect-Text 'version 1.0.21 build 999.999.999.999' | Should -Be 'version 1.0.21 build 999.999.999.999'
    }
    It 'removes tokens, passwords and bearer credentials' {
        # Fake JWT shape assembled at run time (header.payload.signature of made-up text); it protects nothing.
        $fakeJwt = ('eyJ' + 'fakeHeader12345') + '.' + ('eyJ' + 'fakePayload12345') + '.' + 'fakeSignature123'
        $t = Protect-Text ('Authorization: Bearer abc.DEF-123_xyz password=hunter2 "token": "sekret99" key ' + $fakeJwt)
        $t | Should -Not -Match 'abc\.DEF|hunter2|sekret99|fakeHeader'
        $t | Should -Match '<secret>'
    }
    It 'removes long opaque strings but keeps migration names and plain words' {
        $secret = 'Zk3pQ9vL2mX8cR5tY7uW1nB4dF6gH0jA2sD4fG6h'
        Protect-Text "k=$secret" | Should -Not -Match 'Zk3pQ9'
        Protect-Text '20261219123456_AddMessageFolderReceivedDateIndexForTheListQuery applied' | Should -Match '20261219123456_AddMessage'
    }
    It 'hides message subjects and bodies' {
        $t = Protect-Text 'Stored message Subject: Salary for March, From: x'
        $t | Should -Not -Match 'Salary'
        $t | Should -Match 'Subject: <content>'
    }
    It 'replaces registered computer, user and domain names, also inside paths' {
        Register-KnownValue -Kind host -Value 'LAB-PC07'
        Register-KnownValue -Kind user -Value 'jkowalski'
        $t = Protect-Text 'LAB-PC07 ran C:\Users\jkowalski\AppData as jkowalski; lab-pc07.corp.local'
        $t | Should -Not -Match 'LAB-PC07|jkowalski|corp\.local'
    }
    It 'rewrites C:\Users\<name> even for unknown users and keeps the rest of the path' {
        $t = Protect-Text 'C:\Users\someone\AppData\Local\x.log'
        $t | Should -Match '^C:\\Users\\user-[0-9a-f]{8}\\AppData\\Local\\x\.log$'
    }
    It 'keeps well-known SIDs and replaces user SIDs' {
        Protect-Text 'S-1-5-18' | Should -Be 'S-1-5-18'
        Protect-Text 'S-1-5-21-111-222-333-1001' | Should -Match '^sid-[0-9a-f]{8}$'
    }
    It 'keeps what is needed for correlation: time stamps, levels, ports and .NET names' {
        $s = '2026-12-20T11:23:05.123+01:00 [ERR] Huherko.FakeSmtp.Server.FakeSmtpServer failed after 12 ms on port 2525'
        Protect-Text $s | Should -Be $s
    }
    It 'gives different labels with different keys and equal labels with equal keys' {
        Initialize-Anonymizer -PseudonymKey 'A'; $a1 = Protect-Text 'x@y.com'
        Initialize-Anonymizer -PseudonymKey 'A'; $a2 = Protect-Text 'x@y.com'
        Initialize-Anonymizer -PseudonymKey 'B'; $b = Protect-Text 'x@y.com'
        $a1 | Should -Be $a2
        $a1 | Should -Not -Be $b
    }
    It 'passes null and empty text through' {
        Protect-Text '' | Should -Be ''
        Protect-Text $null | Should -BeNullOrEmpty
    }
}

Describe 'Protect-Object' {
    BeforeEach { Initialize-Anonymizer -PseudonymKey 'k1' }
    It 'redacts secret keys, pseudonymises identity keys and cleans nested strings' {
        $o = [pscustomobject]@{
            smtpPort = 25; password = 'p@ss'; connectionString = 'Data Source=x'; userName = 'alice'; bindAddress = '0.0.0.0'
            nested = @([pscustomobject]@{ note = 'mail bob@example.com'; apiToken = 'abc' })
        }
        $r = Protect-Object -InputObject $o
        $r['smtpPort'] | Should -Be 25
        $r['password'] | Should -Be '<redacted>'
        $r['connectionString'] | Should -Be '<redacted>'
        $r['userName'] | Should -Match '^id-[0-9a-f]{8}$'
        $r['bindAddress'] | Should -Be '0.0.0.0'
        $r['nested'][0]['note'] | Should -Not -Match 'bob'
        $r['nested'][0]['apiToken'] | Should -Be '<redacted>'
        (ConvertTo-Json $r -Depth 6) | Should -Not -Match 'p@ss|alice|abc\b'
    }
}

Describe 'Resolve-TimeRange' {
    It 'uses the last N hours before now by default' {
        $now = [datetime]'2026-12-20 12:00'
        $r = Resolve-TimeRange -Hours 6 -Now $now
        $r.To | Should -Be $now
        $r.From | Should -Be ([datetime]'2026-12-20 06:00')
    }
    It 'takes explicit From and To' {
        $r = Resolve-TimeRange -From ([datetime]'2026-12-20 10:00') -To ([datetime]'2026-12-20 13:00')
        ($r.To - $r.From).TotalHours | Should -Be 3
    }
    It 'rejects an empty or reversed range' {
        { Resolve-TimeRange -From ([datetime]'2026-12-20 13:00') -To ([datetime]'2026-12-20 10:00') } | Should -Throw '*before*'
    }
}

Describe 'Find-RssDrop' {
    It 'finds the 464 -> 223 MB drop and ignores small ones' {
        $s = @(
            [pscustomobject]@{ time_utc = '2026-12-20T10:21:00Z'; elapsed_min = 1188; rss_mb = '460' }
            [pscustomobject]@{ time_utc = '2026-12-20T10:22:00Z'; elapsed_min = 1189; rss_mb = '464' }
            [pscustomobject]@{ time_utc = '2026-12-20T10:23:00Z'; elapsed_min = 1190; rss_mb = '223' }
            [pscustomobject]@{ time_utc = '2026-12-20T10:24:00Z'; elapsed_min = 1191; rss_mb = '215' }
        )
        $d = @(Find-RssDrop -Sample $s)
        $d.Count | Should -Be 1
        $d[0].BeforeMb | Should -Be 464
        $d[0].AfterMb | Should -Be 223
        $d[0].DropPercent | Should -BeGreaterThan 51
        $d[0].ElapsedMin | Should -Be 1190
    }
    It 'returns nothing for a steady series' {
        @(Find-RssDrop -Sample @([pscustomobject]@{ time_utc = 'a'; elapsed_min = 1; rss_mb = '100' }, [pscustomobject]@{ time_utc = 'b'; elapsed_min = 2; rss_mb = '95' })).Count | Should -Be 0
    }
}

Describe 'Get-SortedTimeline and Test-Leak' {
    BeforeEach { Initialize-Anonymizer -PseudonymKey 'k1' }
    It 'sorts by time and drops items without time' {
        $t = Get-SortedTimeline -Item @([pscustomobject]@{ Time = [datetime]'2026-12-20 11:00'; Text = 'b' }, [pscustomobject]@{ Time = $null; Text = 'x' }, [pscustomobject]@{ Time = [datetime]'2026-12-20 10:00'; Text = 'a' })
        ($t.Text -join '') | Should -Be 'ab'
    }
    It 'finds leaked values and e-mail addresses and never reports the value' {
        $d = Join-Path ([IO.Path]::GetTempPath()) ("leak-" + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $d | Out-Null
        try {
            Set-Content (Join-Path $d 'a.txt') 'clean text'
            Set-Content (Join-Path $d 'b.txt') 'contact secret-host-77 or x@y.com'
            Register-KnownValue -Kind host -Value 'secret-host-77'
            $l = @(Test-Leak -Path $d)
            ($l | Where-Object File -EQ 'a.txt').Count | Should -Be 0
            ($l | Where-Object File -EQ 'b.txt').Count | Should -BeGreaterOrEqual 2
            ($l | ConvertTo-Json) | Should -Not -Match 'secret-host-77|x@y\.com'
        }
        finally { Remove-Item $d -Recurse -Force }
    }
}

Describe 'Export-FakeSmtpDiagnostics.ps1' {
    BeforeAll {
        $script:Script = Join-Path $script:Dir 'Export-FakeSmtpDiagnostics.ps1'
        $script:Out = Join-Path ([IO.Path]::GetTempPath()) ("diag-out-" + [guid]::NewGuid().ToString('N'))
    }
    AfterAll { if (Test-Path $script:Out) { Remove-Item $script:Out -Recurse -Force } }

    It '-WhatIf writes nothing and sends nothing' {
        $r = & $script:Script -From '2026-12-20 10:00' -To '2026-12-20 13:00' -BaseUrl 'http://127.0.0.1:1' -ApiToken 'tok-123456' -OutDir $script:Out -WhatIf -InformationAction SilentlyContinue
        Test-Path $script:Out | Should -BeFalse
        ($r -join "`n") | Should -Match '/api/admin/diagnostics'
        ($r -join "`n") | Should -Not -Match 'tok-123456'
    }

    It 'rejects a reversed range' {
        { & $script:Script -From '2026-12-20 13:00' -To '2026-12-20 10:00' -OutDir $script:Out } | Should -Throw '*before*'
    }

    It 'collects from a mock API, anonymises and zips (end to end)' {
        $port = Get-Random -Minimum 20000 -Maximum 40000
        $job = Start-Job -ScriptBlock {
            $l = [Net.HttpListener]::new(); $l.Prefixes.Add("http://127.0.0.1:$($using:port)/"); $l.Start()
            while ($l.IsListening) {
                $c = $l.GetContext(); $p = $c.Request.Url.AbsolutePath.ToLower()
                $body = switch ($p) {
                    '/api/version' { '{"version":"1.0.21","informationalVersion":"1.0.21+abc"}' }
                    '/api/server' { '{"smtpPort":25,"password":"hunter2","hostName":"mail.secret-corp.example","users":["boss@secret-corp.example"]}' }
                    '/api/admin/diagnostics' { '{"application":{"version":"1.0.21","startedAt":"2026-12-20T10:23:00Z","uptimeSeconds":120,"workingSetBytes":1},"warnings":["Retention off for boss@secret-corp.example"]}' }
                    '/api/serverlog/entries' { '[{"timestamp":"2026-12-20T10:24:00","level":"Error","source":"X","formattedMessage":"Connection from 10.9.8.7 failed Subject: Payroll","exception":null},{"timestamp":"2026-12-20T10:25:00","level":"Information","source":"X","formattedMessage":"ok","exception":null}]' }
                    '/api/sessions' { '{"results":[],"count":0}' }
                    default { $c.Response.StatusCode = 404; '{}' }
                }
                $b = [Text.Encoding]::UTF8.GetBytes($body); $c.Response.ContentType = 'application/json'
                $c.Response.OutputStream.Write($b, 0, $b.Length); $c.Response.Close()
            }
        }
        try {
            # Wait until the mock answers (starting a job can take a while on a loaded runner).
            $ready = $false
            for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
                try { $null = Invoke-RestMethod -Uri "http://127.0.0.1:$port/api/version" -TimeoutSec 2; $ready = $true } catch { Start-Sleep -Milliseconds 500 }
            }
            $ready | Should -BeTrue
            $soak = Join-Path $script:Out 'soak.csv'
            New-Item -ItemType Directory -Force -Path $script:Out | Out-Null
            @('time_utc,elapsed_min,sent,acked,failed,refused,api_ok,api_fail,api_p50_ms,api_p95_ms,api_p99_ms,cpu_pct,rss_mb,threads,handles'
              '2026-12-20T10:22:00Z,1189,1,1,0,0,1,0,1,1,1,1,464,10,100'
              '2026-12-20T10:23:00Z,1190,1,1,0,0,1,0,1,1,1,1,223,10,100') | Set-Content $soak
            $zip = & $script:Script -From '2026-12-20 00:00' -To '2026-12-21 00:00' -BaseUrl "http://127.0.0.1:$port" -ApiToken 'tok-ABCDEF123456' -SoakSamples $soak -OutDir $script:Out -PseudonymKey 'test' -InformationAction SilentlyContinue
            $zip.Extension | Should -Be '.zip'
            $x = Join-Path $script:Out 'x'
            Expand-Archive $zip.FullName -DestinationPath $x
            $names = (Get-ChildItem $x).Name
            $names | Should -Contain 'summary.md'
            $names | Should -Contain 'manifest.json'
            $names | Should -Contain 'server-log.json'
            $names | Should -Contain 'soak-rss-drops.json'
            $all = (Get-ChildItem $x -Recurse -File | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n"
            $all | Should -Not -Match 'hunter2|secret-corp|boss@|10\.9\.8\.7|Payroll|tok-ABCDEF123456'
            (Get-Content (Join-Path $x 'summary.md') -Raw) | Should -Match 'Memory fell 464 -> 223'
            (Get-Content (Join-Path $x 'summary.md') -Raw) | Should -Match 'restarted in the range'
            (Get-Content (Join-Path $x 'server-log.json') -Raw) | Should -Match 'Connection from ip-[0-9a-f]{8} failed'
        }
        finally { Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue }
    }
}
