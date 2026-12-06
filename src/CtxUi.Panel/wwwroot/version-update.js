export async function requestUpdate() {
    const response = await fetch("version-update/token", { redirect: "error", cache: "no-store" });
    if (!response.ok)
        throw new Error("Could not verify the administrator session.");

    const { headerName, requestToken } = await response.json();
    const update = await fetch("version-update/", {
        method: "POST",
        headers: { [headerName]: requestToken },
        redirect: "error",
    });
    if (update.status !== 202)
        throw new Error("The systemd update service did not accept the request.");
}
