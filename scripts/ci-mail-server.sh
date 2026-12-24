#!/usr/bin/env bash
# A real mail server for the tests (RealMailServerTests), only for the disposable machines of CI: it adds an authority to those
# trusted by the machine. It accepts mail for example.invalid only, only encrypted, and puts all of it in one folder.
set -euo pipefail
work="${RUNNER_TEMP:?only in CI}/mail"
mkdir -p "$work"

export DEBIAN_FRONTEND=noninteractive
echo 'postfix postfix/main_mailer_type select No configuration' | sudo debconf-set-selections
sudo apt-get update -qq
sudo apt-get install -y -qq --no-install-recommends postfix

# As in a company: the server has a certificate of an internal authority, which says nothing about revocation.
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj '/CN=Prova Autorita' -keyout "$work/ca.key" -out "$work/ca.crt" \
  -addext 'basicConstraints=critical,CA:TRUE' -addext 'keyUsage=critical,keyCertSign,cRLSign'
openssl req -newkey rsa:2048 -nodes -subj '/CN=localhost' -keyout "$work/server.key" -out "$work/server.csr"
openssl x509 -req -in "$work/server.csr" -CA "$work/ca.crt" -CAkey "$work/ca.key" -CAcreateserial -days 1 -out "$work/server.crt" \
  -extfile <(printf 'subjectAltName=DNS:localhost\nextendedKeyUsage=serverAuth\n')
sudo cp "$work/ca.crt" /usr/local/share/ca-certificates/ti-test.crt
sudo update-ca-certificates
sudo install -m 600 -o root "$work/server.key" /etc/postfix/server.key
sudo install -m 644 -o root "$work/server.crt" /etc/postfix/server.crt

sudo mkdir -p /var/mail/ti
sudo chown "$(id -u):$(id -g)" /var/mail/ti
sudo tee /etc/postfix/main.cf > /dev/null <<EOF
compatibility_level = 3.6
myhostname = relay.example.invalid
inet_interfaces = loopback-only
mynetworks = 192.0.2.0/24
mydestination =
smtpd_tls_security_level = encrypt
smtpd_tls_cert_file = /etc/postfix/server.crt
smtpd_tls_key_file = /etc/postfix/server.key
smtpd_tls_received_header = yes
smtpd_relay_restrictions = reject_unauth_destination
virtual_mailbox_domains = example.invalid
virtual_mailbox_base = /var/mail/ti
virtual_mailbox_maps = static:all/
virtual_uid_maps = static:$(id -u)
virtual_gid_maps = static:$(id -g)
virtual_minimum_uid = 100
maillog_file = /var/log/ti-mail.log
EOF
sudo postfix check
sudo postfix start
for _ in $(seq 1 30); do
  if timeout 5 bash -c 'exec 3<>/dev/tcp/127.0.0.1/25; read -r -t 4 line <&3; [[ $line == 220* ]]'; then
    echo "TI_TEST_MAILBOX=/var/mail/ti/all/new" >> "$GITHUB_ENV"
    mkdir -p /var/mail/ti/all/new /var/mail/ti/all/cur /var/mail/ti/all/tmp
    echo 'The mail server answers.'
    exit 0
  fi
  sleep 1
done
sudo cat /var/log/ti-mail.log || true
exit 1
