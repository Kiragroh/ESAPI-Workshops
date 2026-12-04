"""Kleiner, rein lesender ARIA-FHIR-Client fuer die Summit-Demos.

Zeigt die vier Dinge, die jeder FHIR-Client braucht:
  1. Konfiguration ohne Geheimnisse im Code  (load_config)
  2. OAuth2 Client Credentials               (get_token)
  3. GET mit Bearer-Token                    (FhirClient.get)
  4. Blaettern ueber Bundle.link "next"      (FhirClient.search)

Der Client sendet einen POST an den Token-Dienst und liest FHIR-Ressourcen per GET.
"""
from __future__ import annotations

import os
from pathlib import Path
from urllib.parse import urljoin, urlsplit

import requests

PREFIX = "ARIA_FHIR_"
REQUIRED = ("TOKEN_URL", "BASE_URL", "CLIENT_ID", "CLIENT_SECRET")


def load_config(env_file: str | None = None) -> dict[str, str]:
    """Liest ARIA_FHIR_* aus der Umgebung und optional aus einer .env-Datei.

    Werte werden nie ausgegeben. Vorlage: config.example.env
    """
    values = {k[len(PREFIX):]: v for k, v in os.environ.items() if k.startswith(PREFIX)}
    # Standardort ausserhalb des (geteilten) Skriptordners: %LOCALAPPDATA%\ScriptingSummit\.env
    standard = Path(os.environ.get("LOCALAPPDATA", Path.home())) / "ScriptingSummit" / ".env"
    path = Path(env_file or os.environ.get("ARIA_FHIR_ENV_FILE", standard))
    if path.is_file():
        for line in path.read_text(encoding="utf-8-sig").splitlines():
            key, sep, value = line.strip().partition("=")
            if sep and key.startswith(PREFIX):
                values.setdefault(key[len(PREFIX):], value.strip().strip('"'))
    missing = [PREFIX + k for k in REQUIRED if not values.get(k)]
    if missing:
        raise SystemExit("Konfiguration fehlt: " + ", ".join(missing) + "  (siehe config.example.env)")
    return values


def new_session(config: dict[str, str]) -> requests.Session:
    """TLS bleibt immer geprueft. Interne/selbstsignierte Serverzertifikate werden ueber
    ARIA_FHIR_CA_BUNDLE (PEM-Datei) vertraut - nicht ueber verify=False."""
    session = requests.Session()
    if config.get("CA_BUNDLE"):
        session.verify = config["CA_BUNDLE"]
    else:
        try:  # sonst den Windows-Zertifikatsspeicher verwenden
            import truststore

            truststore.inject_into_ssl()
        except ImportError:
            pass
    return session


def https_origin(url: str) -> tuple[str, str, int]:
    """Prueft das HTTPS-Ziel vor der Uebergabe von Zugangsdaten."""
    try:
        parts = urlsplit(url)
        if (parts.scheme == "https" and parts.hostname and parts.username is None
                and parts.password is None and not parts.fragment and "\\" not in url
                and not any(c.isspace() or ord(c) < 32 or ord(c) == 127 for c in url)):
            return parts.scheme, parts.hostname, 443 if parts.port is None else parts.port
    except ValueError:
        pass
    raise RuntimeError("Ungueltiges HTTPS-Ziel.")


def json_response(response: requests.Response, service: str) -> dict:
    if not 200 <= response.status_code < 300:
        raise RuntimeError(f"{service}: HTTP {response.status_code}.")
    try:
        payload = response.json()
    except ValueError:
        raise RuntimeError(f"{service}: ungueltige JSON-Antwort.") from None
    if not isinstance(payload, dict):
        raise RuntimeError(f"{service}: JSON-Objekt erwartet.")
    return payload


def get_token(config: dict[str, str], scope: str, session: requests.Session | None = None) -> dict:
    """OAuth2 Client Credentials. Rueckgabe: Token-Antwort des Servers (nicht ausgeben!)."""
    https_origin(config["TOKEN_URL"])
    try:
        response = (session or new_session(config)).post(
            config["TOKEN_URL"],
            data={
                "grant_type": "client_credentials",
                "client_id": config["CLIENT_ID"],
                "client_secret": config["CLIENT_SECRET"],
                "scope": scope,
            },
            timeout=30, allow_redirects=False,
        )
    except (requests.RequestException, OSError):
        raise RuntimeError("Token-Dienst: Verbindungsfehler.") from None
    payload = json_response(response, "Token-Dienst")
    if not isinstance(payload.get("access_token"), str) or not payload["access_token"].strip():
        raise RuntimeError("Token-Dienst: Zugriffstoken fehlt.")
    return payload


class FhirClient:
    def __init__(self, config: dict[str, str], scope: str):
        self.base = config["BASE_URL"].rstrip("/")
        self.origin = https_origin(self.base)
        self.http = new_session(config)
        self.token = get_token(config, scope, self.http)
        self.http.headers.update(
            {"Authorization": "Bearer " + self.token["access_token"], "Accept": "application/fhir+json"}
        )

    def get(self, path_or_url: str, params: dict | None = None) -> dict:
        if not isinstance(path_or_url, str) or not path_or_url:
            raise RuntimeError("Ungueltiger FHIR-Link.")
        try:
            url = urljoin(self.base + "/", path_or_url)
        except ValueError:
            raise RuntimeError("Ungueltiger FHIR-Link.") from None
        if https_origin(url) != self.origin:
            raise RuntimeError("FHIR-Link verweist auf einen anderen Ursprung.")
        try:
            response = self.http.get(url, params=params, timeout=60, allow_redirects=False)
        except (requests.RequestException, OSError):
            raise RuntimeError("FHIR: Verbindungsfehler.") from None
        payload = json_response(response, "FHIR")
        if payload.get("resourceType") == "OperationOutcome":
            raise RuntimeError(f"FHIR: OperationOutcome (HTTP {response.status_code}).")
        return payload

    def search(self, resource: str, params, max_pages: int = 20):
        """Liefert alle Ressourcen einer Suche und folgt Bundle.link relation=next."""
        bundle = self.get(resource, params)
        for _ in range(max_pages):
            for entry in bundle.get("entry", []):
                yield entry["resource"]
            next_url = next((l["url"] for l in bundle.get("link", []) if l.get("relation") == "next"), None)
            if not next_url:
                return
            bundle = self.get(next_url)
        raise RuntimeError(f"Mehr als {max_pages} Seiten - Suche eingrenzen oder max_pages erhoehen.")
