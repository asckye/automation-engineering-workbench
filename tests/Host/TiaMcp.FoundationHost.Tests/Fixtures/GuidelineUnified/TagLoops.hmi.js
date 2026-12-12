// Authored fixture (FEAT-GUIDE-a2): per-item tag access in loops of a Unified global script module.
export function CopyRecipe(names) {
    for (let i = 0; i < names.length; i++) {
        const value = Tags("Recipe_" + names[i]).Read();
        Tags("Target_" + names[i]).Write(value);
    }
}

export function ResetAll(names) {
    names.forEach(function (name) {
        HMIRuntime.Tags(name).Write(0);
    });
}

export function ScanLines(lines) {
    for (const line of lines) {
        for (let k = 0; k < 3; k++) {
            const tag = Tags("Line_Speed");
            tag.Read();
        }
    }
}

export function BatchCopy(names, store) {
    const set = store.Load(names);
    for (const name of names) {
        set.Read();
        HMIRuntime.Trace(name);
    }
}

export function Deferred(names) {
    for (const name of names) {
        const later = () => Tags(name).Read();
        HMIRuntime.Trace(typeof later);
    }
    // for (const n of names) { Tags(n).Read(); }
    const text = "while (true) { Tags('x').Read(); }";
    return text.length + names.map(n => n.length).length;
}
