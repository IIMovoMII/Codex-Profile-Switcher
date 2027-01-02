Set shell = CreateObject("WScript.Shell")
entry = CreateObject("Scripting.FileSystemObject").GetParentFolderName(WScript.ScriptFullName)
mode = ""
If WScript.Arguments.Count > 0 Then
    If WScript.Arguments.Count <> 1 Or WScript.Arguments(0) <> "demo" Then WScript.Quit 2
    mode = " demo"
End If
If CreateObject("Scripting.FileSystemObject").FileExists(entry & "\Switcher.exe") Then
    WScript.Quit shell.Run("""" & entry & "\Switcher.exe""" & mode, 0, True)
End If
shell.Run "powershell.exe -NoProfile -ExecutionPolicy Bypass -File """ & entry & "\Run.ps1""" & mode, 0, False
