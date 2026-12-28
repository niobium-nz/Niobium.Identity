"""Validate the current required public HTTP function metadata; no host or deployment access."""


class PublishError(ValueError):
    pass


def require(condition, message="Identity publish route metadata mismatch."):
    if not condition:
        raise PublishError(message)


def require_canonical_fields(row, *known):
    """Do not let a competing spelling of an interpreted field imply equivalence."""
    require(type(row) is dict and all(type(key) is str for key in row))
    spellings = {key.casefold(): key for key in known}
    require(all(key.casefold() not in spellings or key == spellings[key.casefold()]
                for key in row))


# Current source declares these Function/HttpTrigger attributes. The auth and
# profile route constants are from the current pinned Niobium.Identity package.
# This is the existing contract only; change it together with the corresponding
# application source at a later route migration.
ASSEMBLY = "Niobium.Identity.API.Server.dll"
REQUIRED_FUNCTIONS = {
    "Authenticate": ("Niobium.Identity.API.Server.Authenticate.RunAsync", "req",
                     "auth", ("get", "post")),
    "EmailChallenges": ("Niobium.Identity.API.Server.EmailChallenges.RunAsync", "request",
                        "applications/{application:guid}/email-challenges", ("post",)),
    "GetProfile": ("Niobium.Identity.API.Server.Profile.GetProfile", "req",
                   "profile/{tenant}/{user}", ("get",)),
    "SetProfile": ("Niobium.Identity.API.Server.Profile.SetProfile", "req",
                   "profile/{tenant}/{user}", ("put",)),
}


def verify_current_http_functions(functions):
    """Check exactly the declared fields of each required existing HTTP trigger.

    The caller owns bounded JSON decoding and actual artifact selection. Extra
    unrelated function entries remain allowed as before; their presence does not
    establish a closed inventory of all routes in the package.
    """
    require(type(functions) is list and 0 < len(functions) <= 64)
    require(all(type(row) is dict and type(row.get("name")) is str
                for row in functions))
    for row in functions:
        require_canonical_fields(row, "name")
    names = [row["name"] for row in functions]
    required_spellings = {name.casefold(): name for name in REQUIRED_FUNCTIONS}
    require(len(names) == len(set(names))
            and all(name.casefold() not in required_spellings
                    or name == required_spellings[name.casefold()] for name in names))
    by_name = {row["name"]: row for row in functions}

    for name, (entry_point, parameter, route, methods) in REQUIRED_FUNCTIONS.items():
        require(name in by_name)
        row = by_name[name]
        require_canonical_fields(row, "name", "language", "scriptFile", "entryPoint", "bindings")
        require(row.get("language") == "dotnet-isolated"
                and row.get("scriptFile") == ASSEMBLY
                and row.get("entryPoint") == entry_point)
        bindings = row.get("bindings")
        require(type(bindings) is list and all(type(binding) is dict
                                                for binding in bindings))
        for binding in bindings:
            require_canonical_fields(binding, "type")
            kind = binding.get("type")
            require(not isinstance(kind, str) or kind.casefold() != "httptrigger" or kind == "httpTrigger")
        triggers = [binding for binding in bindings if binding.get("type") == "httpTrigger"]
        require(len(triggers) == 1)
        trigger = triggers[0]
        require_canonical_fields(trigger, "name", "direction", "type", "authLevel", "route", "methods")
        require(trigger.get("name") == parameter
                and trigger.get("direction") == "In"
                and trigger.get("authLevel") == "Anonymous"
                and trigger.get("route") == route)
        actual_methods = trigger.get("methods")
        require(type(actual_methods) is list
                and all(type(method) is str for method in actual_methods)
                and len(actual_methods) == len(methods)
                and set(actual_methods) == set(methods))
