"""ZAP hook (zap-api-scan.py --hook): sends the API token of the throw-away test user with every request.
The token is read from /zap/wrk/zap-token.txt, which exists only inside the CI job and is deleted afterwards."""


def zap_started(zap, target):
    with open("/zap/wrk/zap-token.txt", encoding="utf-8") as f:
        token = f.read().strip()
    zap.replacer.add_rule(description="api-token", enabled="true", matchtype="REQ_HEADER", matchstring="Authorization",
                          matchregex="false", replacement="Bearer " + token, initiators="")
