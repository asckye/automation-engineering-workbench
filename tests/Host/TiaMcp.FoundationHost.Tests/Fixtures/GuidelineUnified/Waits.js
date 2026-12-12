// Authored fixture (FEAT-GUIDE-a2): blocking loops and their guards.
export function WaitHalfSecond() {
    const start = Date.now();
    while (Date.now() - start < 500) { }
}

export function WaitForReady() {
    while (!Tags("Pump_Ready").Read()) { }
}

export function WaitDate() {
    const begin = new Date();
    do { } while (new Date() - begin < 200);
}

export function Heartbeat() {
    for (;;) {
        Tags("Heartbeat").Write(1);
    }
}

export function Drain(items) {
    while (true) {
        if (items.pop() === undefined) break;
    }
    outer: while (true) {
        for (;;) {
            break outer;
        }
    }
    while (true) {
        return items.length;
    }
}

export async function WaitReadyAsync() {
    while (!Tags("Pump_Ready").Read()) {
        await Pause(100);
    }
}

function Pause(ms) { return Promise.resolve(ms); }
// while (true) { }
