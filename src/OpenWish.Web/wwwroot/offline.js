let language;
try {
    language = localStorage.getItem("openwish.language");
} catch {
    // Some browsers disable local storage.
}

if ((language ?? navigator.languages.find(value => /^(en|uk)(-|$)/i.test(value)))?.toLowerCase().startsWith("uk")) {
    document.documentElement.lang = "uk";
    document.title = "Немає з’єднання - OpenWish";
    document.getElementById("offline-en").hidden = true;
    document.getElementById("offline-uk").hidden = false;
}
