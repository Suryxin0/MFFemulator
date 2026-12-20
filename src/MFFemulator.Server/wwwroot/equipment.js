for (const select of document.querySelectorAll("[data-equipment-choice]")) {
    const field = select.closest("fieldset").querySelector(".equipment-value");
    const input = field.querySelector("input");
    const displayUnit = field.querySelector("[data-equipment-unit]");
    function displayValue(clear) {
        const option = select.selectedOptions[0];
        const unit = option.dataset.unit;
        field.hidden = !unit;
        input.disabled = !unit;
        input.step = option.dataset.step;
        input.placeholder = option.dataset.default;
        displayUnit.textContent = unit ? `（${unit}）` : "";
        if (clear) input.value = "";
    }
    displayValue(false);
    select.addEventListener("change", () => displayValue(true));
}
