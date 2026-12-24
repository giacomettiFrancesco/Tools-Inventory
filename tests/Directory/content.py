"""Fills, or hardens, the invented domain of provision.sh. Everything here is invented.

Usage, as root: content.py fill <file for the tests> | content.py harden
The password of the service account is in TI_SERVICE_PASSWORD.
"""
import json
import os
import sys

import ldb
from samba.auth import system_session
from samba.dcerpc import misc, security
from samba.ndr import ndr_unpack
from samba.param import LoadParm
from samba.samdb import SamDB

PEOPLE = 1200
ENABLED = "544"  # Ordinary account, no password required: nobody signs in with these.
DISABLED = "546"
SECURITY = -2147483648
GLOBAL, LOCAL, UNIVERSAL = 2, 4, 8

parameters = LoadParm()
parameters.load_default()
domain = SamDB(session_info=system_session(), lp=parameters)
root = str(domain.domain_dn())
unit = "OU=Prova," + root
known = {}

# The names under which Kerberos knows the LDAP service. Samba adds them from its service "dnsupdate", which is off here.
SERVICE_NAMES = [
    "ldap/dc1.ti.example.invalid", "ldap/DC1", "ldap/dc1.ti.example.invalid/ti.example.invalid", "ldap/dc1.ti.example.invalid/TIPROVA"]


def dn(name):
    """Every byte that is not a letter, a digit or a space is escaped, so any name is a value."""
    safe = "".join(chr(b) if chr(b).isalnum() and b < 128 or b == 32 else "\\%02X" % b for b in name.encode())
    return "CN=%s,%s" % (safe, unit)


def remember(account, name):
    found = domain.search(base=dn(name), scope=ldb.SCOPE_BASE, attrs=["objectSid", "objectGUID"])[0]
    known[account] = {
        "sid": str(ndr_unpack(security.dom_sid, found["objectSid"][0])),
        "objectGuid": str(ndr_unpack(misc.GUID, found["objectGUID"][0])),
    }


def person(account, name, state=ENABLED, **attributes):
    """The display name is given apart: a person may have none."""
    domain.add({
        "dn": dn(name), "objectClass": "user", "sAMAccountName": account, "userAccountControl": state,
        "userPrincipalName": account + "@ti.example.invalid", **attributes})
    remember(account, name)


def group(name, kind=SECURITY + GLOBAL, members=()):
    entry = {"dn": dn(name), "objectClass": "group", "sAMAccountName": name, "groupType": str(kind)}
    if members:
        entry["member"] = [dn(m) for m in members]
    domain.add(entry)
    remember(name, name)


def register_service():
    controller = domain.search(base=root, scope=ldb.SCOPE_SUBTREE, expression="(sAMAccountName=DC1$)", attrs=["servicePrincipalName"])[0]
    present = [str(name).lower() for name in controller.get("servicePrincipalName", [])]
    missing = [name for name in SERVICE_NAMES if name.lower() not in present]
    if missing:
        change = ldb.Message(controller.dn)
        change["servicePrincipalName"] = ldb.MessageElement(missing, ldb.FLAG_MOD_ADD, "servicePrincipalName")
        domain.modify(change)
    print("Names of the service: before %s, added %s" % (present, missing))


def fill(file):
    register_service()
    domain.newuser("svc-web", os.environ["TI_SERVICE_PASSWORD"])
    domain.add({"dn": unit, "objectClass": "organizationalUnit"})
    domain.transaction_start()
    for number in range(1, PEOPLE + 1):
        account, name = "persona%04d" % number, "Persona %04d" % number
        person(account, name, displayName=name, mail=account + "@example.invalid", department="Prove")
    domain.transaction_commit()

    # Names that somebody could choose to disturb who reads them.
    person("ostile1", "Ostile 1", displayName="*)(objectClass=*")
    person("ostile2", "Rossi (Ufficio) \\ Prova*, O=Altra", displayName="Rossi (Ufficio) \\ Prova*, O=Altra")
    person("ostile3", "Ostile 3", displayName="<script>alert(1)</script>")
    person("unicode", "Unicode", displayName="Nicol\u00f2 \u00dcnal \u674e \U0001F527")
    person("lungo", "Lungo", displayName="L" * 256)
    person("senzanome", "Senza nome")
    person("disabilitata", "Disabilitata", DISABLED, displayName="Disabilitata")

    person("prima", "Prima", displayName="Prima")
    domain.rename(dn("Prima"), dn("Dopo"))
    change = ldb.Message(ldb.Dn(domain, dn("Dopo")))
    change["sAMAccountName"] = ldb.MessageElement("dopo", ldb.FLAG_MOD_REPLACE, "sAMAccountName")
    change["displayName"] = ldb.MessageElement("Dopo", ldb.FLAG_MOD_REPLACE, "displayName")
    domain.modify(change)
    remember("dopo", "Dopo")

    person("ricreato", "Ricreato", displayName="Ricreato")
    known["ricreato (prima)"] = known["ricreato"]
    domain.delete(dn("Ricreato"))
    person("ricreato", "Ricreato", displayName="Ricreato")

    domain.add({"dn": dn("Macchina"), "objectClass": "computer", "sAMAccountName": "macchina$", "userAccountControl": "4128", "displayName": "Macchina"})
    remember("macchina$", "Macchina")
    domain.add({"dn": dn("Contatto"), "objectClass": "contact", "displayName": "Contatto", "mail": "contatto@example.invalid"})

    group("TI-Interni", members=["Persona 0001"])
    group("TI-Lettori", members=["TI-Interni"])
    group("TI-Locale", SECURITY + LOCAL)
    group("TI-Universale", SECURITY + UNIVERSAL)
    group("TI-Strano (uno) & due")
    group("TI-Posta", GLOBAL)

    group("TI-Vecchio")
    domain.rename(dn("TI-Vecchio"), dn("TI-Nuovo"))
    change = ldb.Message(ldb.Dn(domain, dn("TI-Nuovo")))
    change["sAMAccountName"] = ldb.MessageElement("TI-Nuovo", ldb.FLAG_MOD_REPLACE, "sAMAccountName")
    domain.modify(change)
    remember("TI-Nuovo", "TI-Nuovo")
    if known["TI-Nuovo"] != known["TI-Vecchio"]:
        raise SystemExit("A renamed group has changed its identifiers: the domain is not as it should be.")

    group("TI-Rifatto")
    known["TI-Rifatto (prima)"] = known["TI-Rifatto"]
    domain.delete(dn("TI-Rifatto"))
    group("TI-Rifatto")

    with open(file, "w", encoding="utf-8") as output:
        json.dump(known, output)
    print("%d accounts and groups created." % len(known))


def harden():
    """Ordinary accounts leave the group that may read every attribute."""
    where = "CN=Pre-Windows 2000 Compatible Access,CN=Builtin," + root
    members = domain.search(base=where, scope=ldb.SCOPE_BASE, attrs=["member"])[0].get("member", [])
    print("Before: %s" % [str(m) for m in members])
    everybody = [str(m) for m in members if "S-1-5-11" in str(m)]
    if not everybody:
        raise SystemExit("Ordinary accounts were not in the group: this trial would prove nothing.")
    change = ldb.Message(ldb.Dn(domain, where))
    change["member"] = ldb.MessageElement(everybody, ldb.FLAG_MOD_DELETE, "member")
    domain.modify(change)


if sys.argv[1:2] == ["fill"] and len(sys.argv) == 3:
    fill(sys.argv[2])
elif sys.argv[1:] == ["harden"]:
    harden()
else:
    raise SystemExit(__doc__)
