import { dotnet } from "./_framework/dotnet.js";
const canvas = document.querySelector("canvas");
try {
    const runtime = await dotnet.withModuleConfig({ canvas }).create();
    canvas.focus();
    await runtime.runMain("Browser.dll", [new URL("/offer", location.href).href]);
} catch (error) {
    document.querySelector("#status").textContent = String(error);
    console.error(error);
}
