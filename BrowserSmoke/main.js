const result = document.getElementById("result");
try {
    const { dotnet } = await import("./_framework/dotnet.js");
    const runtime = await dotnet.create();
    const args = new URLSearchParams(location.search).has("network") ? [new URL("/offer", location.href).href] : [];
    const code = await runtime.runMain("BrowserSmoke.dll", args);
    if (code !== 0) throw new Error(`Managed exit code ${code}`);
    result.textContent = "PASS";
} catch (error) {
    result.textContent = `FAIL\n${error.stack ?? error}`;
    console.error(error);
}
