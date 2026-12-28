"""Bounded isolated TEST startup aggregate; never return raw telemetry."""
import json
import os
import re
import selectors
import subprocess
import time

from check_identity_environment import BoundaryError, POLICY, check_plan, require
from email_delivery_resource_binding import guid

PHASES = (
    "raw-authority", "builder", "web", "composed-authority", "descriptor",
    "registration", "middleware", "host-build", "host-run",
)
FIXED_MARKERS = {
    **{"IdentityBootstrapV1:" + phase: phase for phase in PHASES},
    "Identity host and Table authority do not match the retained deployment.": "existing-host-authority",
    "Identity deployment environment and Function App do not match.": "existing-host-site",
    "Identity Table configuration does not match the hosted environment.": "existing-table-route",
    "Identity email delivery configuration does not match the deployed authority.": "existing-descriptor",
    "Identity delivery authority changed during composition.": "existing-composition",
    "No job functions found.": "functions-not-found",
    "No HTTP routes mapped": "http-routes-not-mapped",
}
CATEGORIES = frozenset(FIXED_MARKERS.values()) | {"descriptor-permission"}


def read_json(command, *, launch=subprocess.Popen, timeout=25, maximum=16384):
    # Native runner is Linux. Bound stdout *while reading*, discard stderr,
    # and reap only this owned child even on timeout or excess response.
    deadline = time.monotonic() + timeout
    process = launch(["az", *command, "--output", "json", "--only-show-errors"],
                     stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
    data = bytearray()
    def remaining():
        seconds = deadline - time.monotonic()
        require(seconds > 0, "Startup aggregate unavailable.")
        return seconds
    try:
        with selectors.DefaultSelector() as selector:
            selector.register(process.stdout, selectors.EVENT_READ)
            while True:
                require(bool(selector.select(remaining())), "Startup aggregate unavailable.")
                chunk = os.read(process.stdout.fileno(), min(4096, maximum + 1 - len(data)))
                if not chunk:
                    break
                data.extend(chunk)
                require(len(data) <= maximum, "Startup aggregate unavailable.")
        require(process.wait(timeout=remaining()) == 0, "Startup aggregate unavailable.")
        remaining()
        return json.loads(data)
    finally:
        try:
            if process.poll() is None:
                process.kill()
                process.wait(timeout=1)
        finally:
            process.stdout.close()


def aggregate_query():
    conditions = ", ".join(
        "Text contains " + json.dumps(marker) + ", " + json.dumps(category)
        for marker, category in FIXED_MARKERS.items()
    )
    # The resource-scoped Insights endpoint uses application-centric tables
    # for this existing component (verified against actual TEST). Both the
    # resource coordinate and time interval are set by the caller, never a
    # workspace-wide query. Only fixed category/count rows are returned.
    permission = 'Text contains "identity-email-delivery.json" and Text contains "UnauthorizedAccessException", "descriptor-permission", '
    return ("union traces, exceptions\n"
            "| where timestamp >= ago(15m)\n"
            "| extend Text = strcat(tostring(column_ifexists('message','')), ' ', "
            "tostring(column_ifexists('outerMessage','')), ' ', tostring(column_ifexists('innermostMessage','')), ' ', "
            "tostring(column_ifexists('details','')), ' ', tostring(column_ifexists('customDimensions','')))\n"
            "| extend Category = case(" + permission + conditions + ", '')\n"
            "| where Category != ''\n"
            "| summarize Events=count() by Category\n"
            "| project Category, Events")


def parse_aggregate(response):
    require(isinstance(response, dict) and "error" not in response, "Startup aggregate unavailable.")
    tables = response.get("tables")
    require(isinstance(tables, list) and len(tables) == 1, "Startup aggregate unavailable.")
    table = tables[0]
    require(isinstance(table, dict) and table.get("columns") == [
        {"name": "Category", "type": "string"}, {"name": "Events", "type": "long"}],
        "Startup aggregate unavailable.")
    rows = table.get("rows")
    require(isinstance(rows, list) and len(rows) <= len(CATEGORIES), "Startup aggregate unavailable.")
    counts = {}
    for row in rows:
        require(isinstance(row, list) and len(row) == 2
                and isinstance(row[0], str) and row[0] in CATEGORIES
                and type(row[1]) is int and 0 < row[1] <= 2**63 - 1 and row[0] not in counts,
                "Startup aggregate unavailable.")
        counts[row[0]] = row[1]
    return counts


def native_test_scope(env, read):
    # This optional diagnostic is only used from the existing native TEST
    # deployment after the existing no-address route test still fails.
    # Do not use a local CLI login, add permissions, or query other tiers.
    run_id = env.get("GITHUB_RUN_ID", "")
    if (env.get("GITHUB_ACTIONS") != "true" or env.get("GITHUB_EVENT_NAME") not in
            ("push", "pull_request", "workflow_dispatch")
            or not (0 < len(run_id) <= 20 and run_id.isascii() and run_id.isdigit() and int(run_id) > 0)):
        return None
    policy = json.loads(POLICY.read_text())
    row = check_plan("test", env, policy)
    subscription = guid(env.get("AZURE_SUBSCRIPTION_ID"))
    tenant = guid(env.get("AZURE_TENANT_ID"))
    account = read(["account", "show", "--query", "{id:id,tenantId:tenantId,environmentName:environmentName,state:state}"])
    require(isinstance(account, dict) and account.get("environmentName") == "AzureCloud"
            and account.get("state") == "Enabled" and guid(account.get("id")) == subscription
            and guid(account.get("tenantId")) == tenant, "Startup aggregate unavailable.")
    return row, subscription


def startup_aggregate(env, read=read_json):
    scope = native_test_scope(env, read)
    if scope is None:
        return None
    row, subscription = scope
    # Resource-scoped Logs API: no workspace-wide query, no App Insights
    # instrumentation key, connection string or resource data retrieval.
    # The unchanged function-app.bicep deploys this exact workspace-based component.
    resource = (f"/subscriptions/{subscription}/resourceGroups/{row['resourceGroup']}"
                "/providers/Microsoft.Insights/components/niobiumidentity-appi-test")
    response = read(["rest", "--method", "post",
        "--url", "https://api.loganalytics.azure.com/v1" + resource + "/query",
        "--resource", "https://api.loganalytics.io",
        "--body", json.dumps({"query": aggregate_query(), "timespan": "PT15M"})])
    return parse_aggregate(response)


def report_startup_aggregate(env, read=read_json):
    try:
        counts = startup_aggregate(env, read)
        if counts is None:
            return
        if not counts:
            print("Identity TEST recent 15-minute startup aggregate: no matching fixed categories (not readiness proof).", flush=True)
        else:
            print("Identity TEST recent 15-minute startup aggregate (not exact-run causality): " + ", ".join(
                f"{category}={counts[category]}" for category in sorted(counts)), flush=True)
    except Exception:
        # Optional diagnostic must never disclose unexpected exception text.
        print("Identity TEST startup aggregate unavailable; no permission or data changes attempted.", flush=True)


def test_function_index(env, read=read_json):
    scope = native_test_scope(env, read)
    if scope is None:
        return None
    row, subscription = scope
    # Request only the existing Function's management-plane inventory;
    # project names in the CLI. Do not call appsettings, keys or data endpoints.
    names = read(["functionapp", "function", "list", "--resource-group", row["resourceGroup"],
                  "--name", row["functionApp"], "--subscription", subscription, "--query", "[].name"])
    require(isinstance(names, list) and len(names) <= 64 and all(isinstance(name, str) for name in names),
            "Function index unavailable.")
    expected = {"emailchallenges", (row["functionApp"] + "/EmailChallenges").lower()}
    matches = sum(name.lower() in expected for name in names)
    require(matches <= 1, "Function index unavailable.")
    return "email-trigger-present" if matches else "email-trigger-absent" if names else "empty"


def report_test_function_index(env, read=read_json):
    try:
        result = test_function_index(env, read)
        if result is not None:
            print("Identity TEST management function index: " + result + " (not readiness proof).", flush=True)
    except Exception:
        print("Identity TEST management function index unavailable.", flush=True)


def test_indexed_challenge_route(env, read=read_json):
    scope = native_test_scope(env, read)
    if scope is None:
        return None
    row, subscription = scope
    # The exact Function GET is distinct from key commands. Project only
    # the known route binding, methods, authorization level and disablement.
    info = read(["functionapp", "function", "show", "--resource-group", row["resourceGroup"],
                 "--name", row["functionApp"], "--function-name", "EmailChallenges",
                 "--subscription", subscription, "--query",
                 "{name:name,disabled:isDisabled,bindings:config.bindings[].{type:type,route:route,methods:methods,authLevel:authLevel}}"])
    expected = {"emailchallenges", (row["functionApp"] + "/EmailChallenges").lower()}
    require(isinstance(info, dict) and isinstance(info.get("name"), str) and info["name"].lower() in expected,
            "Indexed challenge route unavailable.")
    disabled = info.get("disabled")
    disablement = "disabled" if disabled is True else "enabled" if disabled is False else "unknown"
    bindings = info.get("bindings")
    require(isinstance(bindings, list) and len(bindings) <= 16
            and all(isinstance(binding, dict) for binding in bindings), "Indexed challenge route unavailable.")
    triggers = [binding for binding in bindings if isinstance(binding.get("type"), str)
                and binding["type"].lower() == "httptrigger"]
    require(len(triggers) == 1, "Indexed challenge route unavailable.")
    trigger = triggers[0]
    route = trigger.get("route")
    methods = trigger.get("methods")
    auth = trigger.get("authLevel")
    return ("expected" if route == "applications/{application:guid}/email-challenges"
            else "different" if isinstance(route, str) else "unknown",
            "post-only" if isinstance(methods, list) and len(methods) == 1
            and isinstance(methods[0], str) and methods[0].lower() == "post"
            else "different" if isinstance(methods, list) and all(isinstance(method, str) for method in methods) else "unknown",
            "anonymous" if isinstance(auth, str) and auth.lower() == "anonymous"
            else "different" if isinstance(auth, str) else "unknown", disablement)


def report_test_indexed_challenge_route(env, read=read_json):
    try:
        result = test_indexed_challenge_route(env, read)
        if result is not None:
            route, methods, auth, disabled = result
            print(f"Identity TEST indexed challenge metadata: route={route}, methods={methods}, auth={auth}, disablement={disabled} (not readiness proof).", flush=True)
    except Exception:
        print("Identity TEST indexed challenge metadata unavailable.", flush=True)


def test_default_hostname(env, read=read_json):
    scope = native_test_scope(env, read)
    if scope is None:
        return None
    row, subscription = scope
    # Read the default hostname only from the exact already admitted site.
    # AzureCloud default hosts follow the bare or secure site-hash/region
    # format. Never route a returned URL, foreign site, port or custom host.
    info = read(["functionapp", "show", "--resource-group", row["resourceGroup"],
                 "--name", row["functionApp"], "--subscription", subscription,
                 "--query", "{name:name,defaultHostName:defaultHostName}"])
    require(isinstance(info, dict) and isinstance(info.get("name"), str)
            and info["name"].lower() == row["functionApp"].lower(), "Default TEST hostname unavailable.")
    return require_test_default_hostname(row["functionApp"], info.get("defaultHostName"))


def require_test_default_hostname(site, host):
    require(isinstance(host, str) and host.isascii() and len(host) <= 253, "Default TEST hostname unavailable.")
    host = host.lower()
    pattern = re.escape(site.lower()) + r"(?:-[a-z0-9]{1,32}\.westus2(?:-[0-9]{2})?)?\.azurewebsites\.net"
    require(re.fullmatch(pattern, host) is not None, "Default TEST hostname unavailable.")
    return host
