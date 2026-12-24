#!/usr/bin/env bash
# Builds an invented Active Directory domain with Samba, on a machine that is thrown away at the end.
# Usage, one step at a time: provision.sh install | create | fill <file> | start | check | harden | diagnose
set -euo pipefail

realm=TI.EXAMPLE.INVALID
domain=ti.example.invalid
host=dc1.$domain
address=127.0.0.2 # Of this machine, but not 127.0.0.1: for that one the client would use the name of the runner.
here=$(cd "$(dirname "$0")" && pwd)

# It replaces the settings of Samba, of Kerberos and of the names of the machine.
if [ "${GITHUB_ACTIONS:-}" != true ] || [ "${RUNNER_ENVIRONMENT:-}" != github-hosted ]; then
  echo "Only on a runner of GitHub, which is thrown away." >&2
  exit 1
fi

answers() { ldapsearch -x -LLL -o nettimeout=3 -H "ldap://$domain" -s base -b "" defaultNamingContext; }

case "${1:-}" in
  install)
    export DEBIAN_FRONTEND=noninteractive
    sudo apt-get update -qq
    sudo -E apt-get install -y -qq samba samba-ad-dc samba-ad-provision samba-dsdb-modules samba-vfs-modules winbind \
      krb5-user ldap-utils libsasl2-modules-gssapi-mit
    # The packages start an ordinary file server, which has nothing to do with a domain controller.
    sudo systemctl disable --now smbd nmbd winbind || true
    sudo systemctl stop samba-ad-dc || true
    samba --version
    ;;
  create)
    password="Ti1-$(openssl rand -hex 16)"
    echo "::add-mask::$password"
    sudo rm -f /etc/samba/smb.conf
    sudo samba-tool domain provision --realm="$realm" --domain=TIPROVA --host-name=dc1 --host-ip="$address" \
      --server-role=dc --dns-backend=SAMBA_INTERNAL --adminpass="$password"
    # Names come from the file below, so the DNS service, whose port is taken here, is not needed.
    sudo sed -i '0,/^\[global\]/s//[global]\n\tserver services = -dns -dnsupdate -nbt/' /etc/samba/smb.conf
    cat /etc/samba/smb.conf
    # The first name is the one that Kerberos uses for the address.
    sudo sed -i "1i $address $host dc1 $domain" /etc/hosts
    sudo tee /etc/krb5.conf > /dev/null << EOF
[libdefaults]
  default_realm = $realm
  dns_lookup_realm = false
  dns_lookup_kdc = false
  dns_canonicalize_hostname = false
  rdns = false
  udp_preference_limit = 1
[realms]
  $realm = {
    kdc = $address
  }
[domain_realm]
  .$domain = $realm
  $domain = $realm
EOF
    getent hosts "$address" "$domain"
    ;;
  fill)
    sudo --preserve-env=TI_SERVICE_PASSWORD /usr/bin/python3 "$here/content.py" fill "$2"
    sudo chmod a+r "$2"
    ;;
  start)
    sudo systemctl unmask samba-ad-dc
    sudo systemctl start samba-ad-dc
    for _ in $(seq 1 60); do
      if answers && kinit svc-web <<< "$TI_SERVICE_PASSWORD"; then
        klist
        exit 0
      fi
      sleep 1
    done
    echo "The domain controller does not answer." >&2
    exit 1
    ;;
  check)
    # The sign-in of the tests, one part at a time, so that a failure says which one: names, library, ticket for the service, protection.
    failed=0
    getent hosts "$address" "$domain" || failed=1
    ls /usr/lib/*/sasl2/libgssapiv2.so || failed=1
    kvno "ldap/$host" || failed=1
    output=$(mktemp)
    ldapwhoami -Y GSSAPI -d 1 -H "ldap://$domain" 2>&1 | tee "$output" || failed=1
    grep -E 'SASL SSF: [1-9]' "$output" || { echo "The connection is not signed and encrypted." >&2; failed=1; }
    klist
    exit "$failed"
    ;;
  harden)
    sudo /usr/bin/python3 "$here/content.py" harden
    ;;
  diagnose)
    # Its own errors must not hide the one that is being looked for.
    set +e
    sudo ss -ltnp
    answers
    klist
    ldapsearch -Y GSSAPI -LLL -H "ldap://$domain" -b "CN=Users,DC=ti,DC=example,DC=invalid" "(sAMAccountName=svc-web)" sAMAccountName userAccountControl
    sudo systemctl status --no-pager samba-ad-dc
    sudo journalctl --no-pager -u samba-ad-dc | tail -n 100
    sudo sh -c 'tail -n 60 /var/log/samba/log.*'
    exit 0
    ;;
  *)
    sed -n '3p' "$0" >&2
    exit 2
    ;;
esac
