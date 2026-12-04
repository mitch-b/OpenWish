// Each language has a [data-offline-language] section in offline.html; English is the first and the fallback.
const sections = [...document.querySelectorAll("[data-offline-language]")];
const available = sections.map(section => section.dataset.offlineLanguage);

let saved;
try {
    saved = localStorage.getItem("openwish.language");
} catch {
    // Some browsers disable local storage.
}

const language = [saved, ...navigator.languages]
    .filter(Boolean)
    .map(value => value.toLowerCase().split("-")[0])
    .find(value => available.includes(value)) ?? available[0];

for (const section of sections) {
    const active = section.dataset.offlineLanguage === language;
    section.hidden = !active;
    if (active) {
        document.documentElement.lang = language;
        document.title = section.dataset.title;
    }
}
