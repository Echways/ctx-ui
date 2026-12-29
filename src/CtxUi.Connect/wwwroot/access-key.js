const keyField = document.getElementById("key");
const visibilityToggle = document.querySelector(".access-key-toggle");

if (keyField && visibilityToggle) {
    visibilityToggle.addEventListener("click", () => {
        const visible = keyField.type === "password";
        const start = keyField.selectionStart;
        const end = keyField.selectionEnd;
        const direction = keyField.selectionDirection;

        keyField.type = visible ? "text" : "password";
        keyField.setSelectionRange(start, end, direction);
        visibilityToggle.setAttribute("aria-pressed", String(visible));
    });
    visibilityToggle.hidden = false;
}
