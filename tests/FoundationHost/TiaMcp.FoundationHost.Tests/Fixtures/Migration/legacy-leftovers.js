// Converted from a Comfort panel VBScript
var level = SmartTags("Tank_Level");
SmartTags("Pump_Start") = 1;
HMIRuntime.Screens("Main").ScreenItems("Lamp_1").Visible = true;
Set lamp = Nothing
MsgBox "Pump started"
document.getElementById("status");
window.setTimeout(function () {}, 100);
alert("done");
Dim counter
