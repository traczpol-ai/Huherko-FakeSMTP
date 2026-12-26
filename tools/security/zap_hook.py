"""ZAP hook (zap-api-scan.py --hook): sends the API token of the throw-away test user with every request and checks the alerts
of the PII rule against the answers that caused them.
The token is read from /zap/wrk/zap-token.txt, which exists only inside the CI job and is deleted afterwards."""
import json
import re

# W3C trace id that ASP.NET puts into every ProblemDetails body: 48 random hexadecimal digits
TRACE_ID = re.compile(r'"traceId":"00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}"')


def zap_started(zap, target):
    with open("/zap/wrk/zap-token.txt", encoding="utf-8") as f:
        token = f.read().strip()
    zap.replacer.add_rule(description="api-token", enabled="true", matchtype="REQ_HEADER", matchstring="Authorization",
                          matchregex="false", replacement="Bearer " + token, initiators="")


def only_in_trace_id(message, evidence):
    """True when the text that the rule matched is part of the random trace id and appears nowhere else in the answer."""
    header, body = message.get("responseHeader") or "", message.get("responseBody") or ""
    return bool(evidence) and evidence in body and evidence not in header and evidence not in TRACE_ID.sub("", body)


def zap_pre_shutdown(zap, out="/zap/wrk/zap-pii.json"):
    """ZAP's PII rule (10062) takes any 13 to 16 digits that pass the Luhn check for a card number, so about one scan in a few hits
    a random trace id, each time at another address. The JSON report has no answers, therefore the check is made here."""
    checked = [{"url": a["url"], "evidence": a["evidence"], "onlyInTraceId": only_in_trace_id(zap.core.message(a["messageId"]), a["evidence"])}
               for a in zap.alert.alerts() if a.get("pluginId") == "10062"]
    print("PII alerts checked against the answers:", json.dumps(checked), flush=True)
    with open(out, "w", encoding="utf-8") as f:
        json.dump(checked, f, indent=1)
