// One binary LES packet per SCTP message. Externally negotiated stream IDs match the server.
export async function connect(url, ice, maxReliable, maxUnreliable, byteLimit, countLimit) {
    const pc = new RTCPeerConnection({ iceServers: JSON.parse(ice) });
    const s = { pc, byteLimit, packets: [], bytes: 0, error: null };
    const abort = new AbortController();
    const timeout = setTimeout(() => abort.abort(new Error("WebRTC handshake timed out")), 15000);
    function fail(message) {
        s.error ??= message;
        abort.abort(new Error(message));
    }
    // Install each listener before testing its condition. Also reject an in-flight handshake on close.
    function waitFor(target, event, ready) {
        return new Promise((resolve, reject) => {
            const finish = () => {
                if (!abort.signal.aborted && !ready()) return;
                target.removeEventListener(event, finish);
                abort.signal.removeEventListener("abort", finish);
                if (abort.signal.aborted) reject(abort.signal.reason);
                else resolve();
            };
            target.addEventListener(event, finish);
            abort.signal.addEventListener("abort", finish);
            finish();
        });
    }
    try {
        s.reliable = pc.createDataChannel("les-reliable", { negotiated: true, id: 0, ordered: true });
        s.unreliable = pc.createDataChannel("les-unreliable", { negotiated: true, id: 1, ordered: false, maxRetransmits: 0 });
        for (const channel of [s.reliable, s.unreliable]) {
            channel.binaryType = "arraybuffer";
            channel.onclose = () => fail("Data channel closed");
            channel.onerror = e => fail(e.error?.message ?? "Data channel error");
            channel.onmessage = ({ data }) => {
                if (s.error) return;
                const reliable = channel === s.reliable;
                if (!(data instanceof ArrayBuffer) || !data.byteLength || data.byteLength > (reliable ? maxReliable : maxUnreliable))
                    return fail("Invalid data channel message");
                if (s.packets.length >= countLimit || s.bytes + data.byteLength > byteLimit) {
                    if (reliable) fail("Reliable receive queue full");
                    return;
                }
                s.packets.push(new Uint8Array(data));
                s.bytes += data.byteLength;
            };
        }
        pc.onconnectionstatechange = () => {
            if (["closed", "failed"].includes(pc.connectionState)) fail("WebRTC " + pc.connectionState);
        };
        await pc.setLocalDescription(await pc.createOffer());
        await waitFor(pc, "icegatheringstatechange", () => pc.iceGatheringState === "complete");
        const response = await fetch(url, { method: "POST", headers: { "Content-Type": "application/sdp" },
            body: pc.localDescription.sdp, signal: abort.signal });
        if (!response.ok) throw new Error("SDP exchange failed: HTTP " + response.status);
        await pc.setRemoteDescription({ type: "answer", sdp: await response.text() });
        await Promise.all([s.reliable, s.unreliable].map(c => waitFor(c, "open", () => c.readyState === "open")));
        return s;
    } catch (e) {
        pc.close();
        throw e;
    } finally { clearTimeout(timeout); }
}
export function isOpen(s) { return s.reliable.readyState === "open" && s.unreliable.readyState === "open"; }
export function error(s) { return s.error; }
export function receive(s) {
    const packet = s.packets.shift();
    if (!packet) return null;
    s.bytes -= packet.length;
    return packet;
}
export function send(s, bytes, reliable) {
    if (s.error) return;
    const channel = reliable ? s.reliable : s.unreliable;
    if (channel.bufferedAmount + bytes.length > s.byteLimit) {
        if (reliable) s.error = "Reliable send queue full";
        return;
    }
    try { channel.send(bytes); }
    catch (e) { s.error = e.message; }
}
export function close(s) { s.pc.close(); s.packets.length = 0; s.bytes = 0; }
