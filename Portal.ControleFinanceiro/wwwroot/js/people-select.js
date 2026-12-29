document.addEventListener("DOMContentLoaded", async () => {
    const selects = [...document.querySelectorAll("select[data-registered-person]")];
    if (selects.length === 0) return;

    const endpoint = document.body.dataset.registeredPeopleUrl;
    try {
        if (!endpoint) throw new Error("Endpoint de pessoas não configurado.");
        const response = await fetch(endpoint, { credentials: "same-origin", cache: "no-store" });
        if (!response.ok) throw new Error("Não foi possível carregar as pessoas cadastradas.");
        const people = await response.json();
        if (!Array.isArray(people)) throw new Error("Lista de pessoas inválida.");

        for (const select of selects) {
            const previous = select.value;
            select.replaceChildren(new Option("Selecione a pessoa", ""));
            for (const person of people) {
                if (typeof person === "string" && person.trim())
                    select.add(new Option(person, person));
            }
            const match = people.find(person => typeof person === "string" &&
                person.toLocaleLowerCase("pt-BR") === previous.toLocaleLowerCase("pt-BR"));
            select.value = match || "";
            select.dispatchEvent(new Event("input", { bubbles: true }));
        }
    } catch {
        for (const select of selects) {
            if (select.value) continue;
            select.replaceChildren(new Option("Não foi possível carregar as pessoas", ""));
        }
    }
});
