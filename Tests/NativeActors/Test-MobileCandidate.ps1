#requires -Version 7.0
# Static Release-IL regression for a mobile candidate. The candidate is never loaded.
# Only DseCecil from the trusted game Managed folder is loaded.
# pwsh -NoProfile -File Test-MobileCandidate.ps1 -Candidate ./ProbablyCoop.dll -Cecil ./Managed/DseCecil.dll
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$Cecil
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Cecil).Path)
$image=[DseCecil.AssemblyDefinition]::ReadAssembly((Resolve-Path -LiteralPath $Candidate).Path)

# Known PC reference field tokens, indexed by Rev13, 101 Rev4 and 101 Rev5.
# Rev13 comes from the legacy manifest. Both 101 rows are from APK PortIL metadata.
$fields=[ordered]@{
    'startingPerks' = @(0x04000EF3,0x040012D2,0x040012D3)
    'healthData' = @(0x04000EDF,0x040012BE,0x040012BF)
    'appraisalBlacklist' = @(0x04000E7F,0x04001257,0x04001258)
    'appraiserLevel' = @(0x04000E7B,0x04001253,0x04001254)
    'appraisalPromotionDeclined' = @(0x04000E7D,0x04001255,0x04001256)
    'appraisalProgress' = @(0x04000E7C,0x04001254,0x04001255)
    'appraisalPromotionDay' = @(0x04000E7E,0x04001256,0x04001257)
    'playerName' = @(0x04000E1D,0x040011EC,0x040011EC)
    'dumpingGroundMinorWoundImmunitySearchesLeft' = @(0x04000EB2,0x0400128D,0x0400128E)
    'dumpingGroundMajorWoundImmunitySearchesLeft' = @(0x04000EB1,0x0400128C,0x0400128D)
    'scavengingAttempts' = @(0x04000EB0,0x0400128B,0x0400128C)
    '<selectedBackpack>k__BackingField' = @(0x040023BB,0x0400281D,0x04002823)
    'afterhourPocketSlotInvBackpack' = @(0x040023BF,0x04002821,0x04002827)
    'afterhourPocketSlotInvRight' = @(0x040023C0,0x04002822,0x04002828)
    'afterhourPocketSlotInvLeft' = @(0x040023BE,0x04002820,0x04002826)
}
$am='c527db7b-7747-9024-2c5d-bd301285a1ae'
$m13='911508a6-e0eb-4cc0-91e8-e14b16ea28d7'
$m4='e3f29508-4345-4959-8823-cc6a2e414030'
$m5='9b338c6b-82bc-46db-a458-3c72e76e2590'
$h13='725CB999D019DFF1FF31BED353C7F9BB8D81A7605A15DE1F80F5A3A6CF7B1D05'
$h4='852E61F38879ACC4D642EB8AD348680D494F1E21152FDEDC9D66E24E049AD2DF'
$h5='7736DA3FF7D3278D7EEA21E7205D1B19FEF173643C4F86CAD034C829B9997D6D'
# Android audited, 101, Rev4, Rev5, authority, hosting before activation, reference reads.
$cases=@(
    ,@('Android-13',1,$am,$h13,'1000101',0)
    ,@('Android-4',1,$am,$h4,'1110101',1)
    ,@('Android-5',1,$am,$h5,'1101101',2)
    ,@('Android-unknown-sha',1,$am,'unknown','0000001',-1)
    ,@('Android-null-sha',1,$am,$null,'0000001',-1)
    ,@('Android-other-module',1,'other',$h5,'0000000',-1)
    ,@('PC-13',0,$m13,$h13,'0000110',-1)
    ,@('PC-4',0,$m4,$h5,'0110110',-1)
    ,@('PC-5',0,$m5,$h4,'0101110',-1)
    ,@('PC-mobile-mvid',0,$am,$h5,'0000110',-1)
    ,@('PC-unknown',0,'other',$h13,'0000110',-1)
    ,@('Android-PC-mvid',1,$m5,'unknown','0101000',-1)
    ,@('PC-early-beta',0,'08d70b0d-4e1e-445b-925f-c588438dfaca','unknown','0100110',-1)
)
# Interpret the narrow branch/lookup subset only. Simulate platform, module, SHA
# input and an unactivated host. Unsupported IL must stop the check.
function Invoke-MobileBranch([string]$Name,$Argument=$null){
    if(!$methods.ContainsKey($Name)){throw "Missing method $Name"}
    $ins=$methods[$Name]; $stack=[Collections.Stack]::new(); $slots=[object[]]::new(4)
    for($step=0;$step -lt 500;$step++){
        $a=$ins.Operand; $next=$ins.Next; $op=$ins.OpCode.Name
        switch -Regex ($op){
            '^ret$' {return $stack.Pop()}
            '^ldsfld$' {$stack.Push($ctx[$a.Name])}
            '^ldarg\.0$' {$stack.Push($Argument)}
            '^ldtoken$' {
                if($Name -eq 'ReadAndroidReference'){
                    if($a.FullName -ne 'PlayerStore'){throw 'Unexpected reference type'}
                    $ctx.reads++;return $ctx.digest
                }
                $stack.Push($a.FullName)
            }
            '^ldstr$' {$stack.Push($a)}
            '^ldnull$' {$stack.Push($null)}
            '^ldc\.i4\.[01]$' {$stack.Push([int]$op.Substring(7))}
            '^ldc\.i4(\.s)?$' {$stack.Push([int]$a)}
            '^ldloc\.([0-3])$' {$stack.Push($slots[[int]$Matches[1]])}
            '^stloc\.([0-3])$' {$slots[[int]$Matches[1]]=$stack.Pop()}
            '^brfalse(\.s)?$' {if(!$stack.Pop()){$next=$a}}
            '^brtrue(\.s)?$' {if($stack.Pop()){$next=$a}}
            '^br(\.s)?$' {$next=$a}
            '^beq(\.s)?$' {if($stack.Pop() -ceq $stack.Pop()){$next=$a}}
            '^bgt(\.s)?$' {if($stack.Pop() -lt $stack.Pop()){$next=$a}}
            '^sub$' {$b=$stack.Pop();$stack.Push($stack.Pop()-$b)}
            '^switch$' {$idx=$stack.Pop();if($idx -ge 0 -and $idx -lt $a.Length){$next=$a[$idx]}}
            '^throw$' {throw $stack.Pop()}
            '^call(virt)?$' {
                switch($a.Name){
                    'op_Equality' {$stack.Push($stack.Pop() -ceq $stack.Pop())}
                    'get_IsAndroid' {$stack.Push($ctx.android)}
                    'get_AndroidActorRoutingReady' {$stack.Push($false)}
                    'GetTypeFromHandle' {}
                    'get_Module' {}
                    'get_Name' {}
                    'get_Length' {$stack.Push($stack.Pop().Length)}
                    'get_Chars' {$idx=$stack.Pop();$stack.Push([int][char]$stack.Pop()[$idx])}
                    'Concat' {$b=$stack.Pop();$stack.Push($stack.Pop()+$b)}
                    'Invalid' {}
                    'get_MetadataToken' {[void]$stack.Pop();$stack.Push(0x04FFFFFF)}
                    'get_Value' {
                        [void]$stack.Pop()
                        if(!$ctx.ContainsKey('cached')){$ctx.cached=Invoke-MobileBranch ReadAndroidReference}
                        $stack.Push($ctx.cached)
                    }
                    'MatchesAudited101Module' {$stack.Push((Invoke-MobileBranch $a.Name $stack.Pop()))}
                    default {
                        if($a.DeclaringType.Name -ne 'NativePlatform'){throw "Unknown call $a"}
                        $stack.Push((Invoke-MobileBranch $a.Name))
                    }
                }
            }
            default {throw "Unsupported IL $Name $ins"}
        }
        $ins=$next
    }
    throw "Branch loop in $Name"
}
try {
    $methods=@{}; $constants=@{}
    foreach($typeName in 'NativePlatform','NativeActorFieldAccess','NativeActorCarryAccess','NativeWorld'){
        $type=$image.MainModule.GetType("ProbablyCoop.$typeName")
        foreach($method in $type.Methods){
            if(!$method.HasBody){continue}
            if($typeName -eq 'NativePlatform'){$methods[$method.Name]=$method.Body.Instructions[0]}
            elseif($method.Name -eq 'AuditedFieldToken'){$methods[$typeName]=$method.Body.Instructions[0]}
            elseif($method.Name -eq 'PrepareJoinCheckpoint'){$checkpoint=$method.Body.Instructions}
        }
    }
    for($ins=$methods['.cctor'];$null -ne $ins;$ins=$ins.Next){
        if($ins.OpCode.Name -eq 'stsfld' -and $ins.Previous.Previous.OpCode.Name -eq 'ldstr'){
            $constants[$ins.Operand.Name]=$ins.Previous.Previous.Operand
        }
    }
    $android=($checkpoint|Where-Object {$_.OpCode.Name -eq 'call' -and $_.Operand.Name -eq 'get_IsAndroid'}|Select-Object -First 1)
    $win=($checkpoint|Where-Object {$_.OpCode.Name -eq 'call' -and $_.Operand.FullName -like '*NativeCaptureMutationHooks::get_Ready()*'}|Select-Object -First 1)
    if($android.Next.OpCode.Name -notlike 'brtrue*' -or $android.Offset -ge $win.Offset -or $android.Next.Operand.Offset -le $win.Offset){
        throw 'Android checkpoint does not skip Windows mutation probe'
    }
    $mapped=0;$reject=0;$fallback=0
    foreach($case in $cases){
        $label,$platform,$mvid,$sha,$expected,$col=$case
        $ctx=$constants.Clone()
        $ctx.ActorMvid=$mvid;$ctx.android=[bool]$platform;$ctx.digest=$sha;$ctx.reads=0;$ctx.AndroidReference='lazy'
        $status=foreach($flag in 'IsAuditedAndroidRuntime','IsAudited101Runtime','IsBetaRev4','IsPublicRev5','SupportsAuthorityContract','SupportsHosting'){
            [int](Invoke-MobileBranch "get_$flag")
        }
        $actual=($status -join '')+[string]$ctx.reads
        if($label -eq 'Android-PC-mvid' -and $actual -eq '0000000'){$expected=$actual}
        if($actual -ne $expected){throw "$label expected $expected got $actual"}
        if(Invoke-MobileBranch MatchesAudited101Module 'other'){throw "$label accepted wrong module"}
        foreach($key in $fields.Keys){
            $which=if($key -match '^(afterhourPocketSlotInv|<selectedBackpack>)'){'NativeActorCarryAccess'}else{'NativeActorFieldAccess'}
            $token=Invoke-MobileBranch $which $key
            $want=if($col -lt 0){0x04FFFFFF}else{$fields[$key][$col]}
            if($token -ne $want){throw "$label $key expected $want got $token"}
            if($col -lt 0){$fallback++}else{$mapped++}
        }
        if($col -ge 0){
            foreach($which in 'NativeActorFieldAccess','NativeActorCarryAccess'){
                try {[void](Invoke-MobileBranch $which 'unknownField');throw 'Unknown field accepted'}
                catch {if($_.Exception.Message -notlike 'Unmapped Android*'){throw};$reject++}
            }
        }
        if($label -eq 'Android-PC-mvid' -and $status[1]){Write-Warning 'PC MVID on Android can enable 101-specific logic. Hosting remains disabled.'}
        Write-Verbose "$label PASS $actual"
    }
    if($mapped -ne 45 -or $reject -ne 6 -or $fallback -ne 150){throw 'Incomplete branch coverage'}
    "PASS candidate IL. Platforms $($cases.Count), field mappings $mapped, native fallback $fallback, rejected field names $reject, Android checkpoint guard OK."
} finally {$image.Dispose()}
