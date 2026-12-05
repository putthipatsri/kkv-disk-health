Set-Location $PSScriptRoot
& 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe' /nologo /target:winexe /optimize+ /out:KKVDiskHealth.exe /win32manifest:app.manifest /win32icon:app.ico /resource:smartctl.exe,smartctl.exe /r:System.Management.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /codepage:65001 Program.cs
