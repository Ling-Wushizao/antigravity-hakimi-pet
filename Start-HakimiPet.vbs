Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")
dir = fso.GetParentFolderName(WScript.ScriptFullName)
exePath = dir & "\HakimiPet.exe"
shell.Run """" & exePath & """", 0, False
