root = CreateObject("Scripting.FileSystemObject").GetParentFolderName(WScript.ScriptFullName)
mode = ""
If WScript.Arguments.Count > 0 Then
    If WScript.Arguments.Count <> 1 Or WScript.Arguments(0) <> "demo" Then WScript.Quit 2
    mode = " demo"
End If
Set shell = CreateObject("WScript.Shell")
WScript.Quit shell.Run("wscript.exe """ & root & "\CodexProfileSwitcher.vbs""" & mode, 0, True)
