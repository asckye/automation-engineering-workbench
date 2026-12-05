// SmartTags("x"), alert("x") and document.title in comments are ignored
export function UpdateLevel() {
    const level = Tags("Tank_Level").Read();
    Tags("Level_Copy").Write(level);
    HMIRuntime.Trace("level=" + level + " alert( document. window.");
    const text = 'MsgBox SmartTags("y")';
    const item = { document: 1 };
    return item.document + level + text.length;
}
