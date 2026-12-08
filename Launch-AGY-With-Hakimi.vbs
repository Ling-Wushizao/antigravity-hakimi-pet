Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")

agyExe = shell.ExpandEnvironmentStrings("%LOCALAPPDATA%\Programs\antigravity\Antigravity.exe")
petExe = fso.GetParentFolderName(WScript.ScriptFullName) & "\HakimiPet.exe"

If fso.FileExists(agyExe) Then
    shell.Run """" & agyExe & """", 1, False
End If

WScript.Sleep 600

If fso.FileExists(petExe) Then
    shell.Run """" & petExe & """", 0, False
End If
