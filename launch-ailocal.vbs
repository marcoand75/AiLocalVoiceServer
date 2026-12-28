' Zero-flash windowless launcher for AiLocalVoiceServer (Windows)
' Opens the dashboard as an Edge app window with system tray support.
Set fso = CreateObject("Scripting.FileSystemObject")
Set shell = CreateObject("WScript.Shell")
dir = fso.GetParentFolderName(WScript.ScriptFullName)
shell.Run """" & dir & "\run-ailocal.bat""", 0, False
