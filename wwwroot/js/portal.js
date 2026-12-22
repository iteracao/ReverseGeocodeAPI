(function () {
    "use strict";

    function $(id) {
        return document.getElementById(id);
    }

    function setStatus(text, kind) {
        var el = $("status");
        if (!el) {
            return;
        }

        el.textContent = text;
        el.classList.remove("status-neutral", "status-ok", "status-warn", "status-bad");
        var cls = kind === "ok"
            ? "status-ok"
            : kind === "bad"
                ? "status-bad"
                : kind === "warn"
                    ? "status-warn"
                    : "status-neutral";
        el.classList.add(cls);
    }

    function updateExamples() {
        var appBasePath = new URL(".", window.location.href).pathname.replace(/\/$/, "");
        var base = window.location.origin + appBasePath;
        var url = base + "/api/v1/reverse-geocode?lat=40.3479&lon=-8.5941";
        var responseExample = JSON.stringify({
            dataset: "CAOP2025",
            datasetCreatedAtUtc: "2026-03-05T14:27:35.1782843Z",
            dicofre: "060225",
            freguesia: "Cantanhede",
            concelho: "Cantanhede",
            distrito: "Coimbra",
            areaHa: 4176.01,
            descricao: "Cantanhede"
        }, null, 2);

        $("curl").textContent =
            "Replace <email> with the technical email.\n\n" +
            "Linux / macOS\n\n" +
            "curl --user '<email>' '" + url + "'\n\n" +
            "Windows (PowerShell 7 or later)\n\n" +
            "Invoke-RestMethod -Uri '" + url + "' -Authentication Basic -Credential (Get-Credential)";

        $("respOk").textContent =
            "HTTP/1.1 200 OK\n" +
            "Content-Type: application/json; charset=utf-8\n\n" +
            responseExample;

        $("respErr").textContent =
            "Selected error fields\n\n401 Unauthorized\n" +
            "Content-Type: application/problem+json\n" +
            "{\n" +
            "  \"title\": \"Unauthorized\",\n" +
            "  \"status\": 401,\n" +
            "  \"detail\": \"Authorization header is missing or not using Basic authentication.\",\n" +
            "  \"category\": \"platform\",\n" +
            "  \"code\": \"auth_missing_header\",\n" +
            "  \"traceId\": \"00-...\"\n" +
            "}\n\n" +
            "404 Not Found\n" +
            "Content-Type: application/problem+json\n" +
            "{\n" +
            "  \"title\": \"No match found\",\n" +
            "  \"status\": 404,\n" +
            "  \"detail\": \"No Portuguese administrative area was found for the supplied coordinates.\",\n" +
            "  \"category\": \"api\",\n" +
            "  \"code\": \"outside_portugal\",\n" +
            "  \"traceId\": \"00-...\"\n" +
            "}\n\n" +
            "429 Too Many Requests\n" +
            "Content-Type: application/problem+json\n" +
            "{\n" +
            "  \"title\": \"Too many requests\",\n" +
            "  \"status\": 429,\n" +
            "  \"detail\": \"Per-client rate limit exceeded. Please retry later.\",\n" +
            "  \"category\": \"platform\",\n" +
            "  \"code\": \"rate_limit_client_exceeded\",\n" +
            "  \"traceId\": \"00-...\"\n" +
            "}";
    }

    updateExamples();

    if ($("token").value) {
        $("copyGuid").hidden = false;
        $("copyGuid").disabled = false;
        $("copyGuid").addEventListener("click", function () {
            var guid = ($("token").value || "").trim();
            if (!guid) {
                return;
            }

            navigator.clipboard.writeText(guid)
                .then(function () {
                    setStatus("GUID copied", "ok");
                })
                .catch(function () {
                    setStatus("Unable to copy", "bad");
                });
        });
    }
})();
