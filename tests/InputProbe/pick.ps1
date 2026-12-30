Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$el=[System.Windows.Automation.AutomationElement]
$tree=[System.Windows.Automation.TreeScope]
$cond=New-Object System.Windows.Automation.PropertyCondition($el::NameProperty,'DGSelect')
$d=$el::RootElement.FindFirst($tree::Children,$cond)
$byid=New-Object System.Windows.Automation.PropertyCondition($el::AutomationIdProperty,'1148')
$edit=$d.FindFirst($tree::Descendants,$byid)
$edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue((Resolve-Path 'sample file.txt').Path)
Start-Sleep -Milliseconds 500
$btn=$d.FindFirst($tree::Descendants,(New-Object System.Windows.Automation.PropertyCondition($el::AutomationIdProperty,'1')))
$btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
