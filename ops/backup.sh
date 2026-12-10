#!/usr/bin/env bash
set -euo pipefail
umask 077

readonly RCLONE_CONFIG=/run/secrets/rclone_config
readonly RECIPIENT_FILE=/run/secrets/backup_age_recipient
readonly IDENTITY_FILE=/run/secrets/backup_age_identity
readonly HOST_TOKEN_FILE=/run/secrets/backup_host_token
readonly OWNER_PASSWORD_FILE=/run/secrets/pg_owner_password
readonly CONFIG_FILE=/etc/labsoft/backup.conf
BACKUP_DUMP_FILE=
trap 'rm -f -- "${BACKUP_DUMP_FILE:-}" /tmp/pgpass' EXIT

if [[ ! -r "$CONFIG_FILE" ]]; then
  echo "Backup configuration is missing: $CONFIG_FILE" >&2
  exit 1
fi
# shellcheck source=/dev/null
source "$CONFIG_FILE"

mkdir -p "$LOCAL_DIR"

setup_pgpass() {
  local password
  password="$(<"$OWNER_PASSWORD_FILE")"
  if [[ ! "$password" =~ ^[[:xdigit:]]{64}$ ]]; then
    echo "pg_owner_password must be the 64-character hexadecimal secret created by make-secrets.sh." >&2
    return 1
  fi

  umask 077
  printf 'postgres:5432:labsoft:labsoft_owner:%s\n' "$password" > /tmp/pgpass
  export PGPASSFILE=/tmp/pgpass
}

report_status() {
  local destination="$1" ok="$2" size="$3" error="$4" file_name="$5"
  local token body
  token="$(<"$HOST_TOKEN_FILE")"
  if [[ -z "$token" ]]; then
    echo "Backup host token is empty; status was not reported." >&2
    return 1
  fi

  body="$(python3 - "$destination" "$ok" "$size" "$error" "$file_name" <<'PY'
import json
import sys

destination, ok, size, error, file_name = sys.argv[1:]
print(json.dumps({
    "destination": destination,
    "ok": ok == "true",
    "sizeBytes": int(size),
    "error": error or None,
    "fileName": file_name or None,
}))
PY
)"
  if ! printf 'header = "Authorization: Bearer %s"\n' "$token" |
    curl --config - --fail --silent --show-error --output /dev/null \
      --request POST "$STATUS_URL" \
      --header "Content-Type: application/json" \
      --data "$body"; then
    echo "Backup status report failed for destination $destination." >&2
    return 1
  fi
}

run_backup() {
  if ((${#BACKUP_REMOTES[@]} == 0)); then
    echo "No backup remotes are enabled in $CONFIG_FILE." >&2
    return 1
  fi
  for required_file in "$RCLONE_CONFIG" "$RECIPIENT_FILE" "$HOST_TOKEN_FILE" "$OWNER_PASSWORD_FILE"; do
    if [[ ! -s "$required_file" ]]; then
      echo "Required backup secret is missing or empty: $required_file" >&2
      return 1
    fi
  done

  setup_pgpass
  local timestamp file_name output size destination remote_name ok error failed=0 verification_dir
  timestamp="$(date -u +%Y%m%d_%H%M%S)"
  file_name="labsoft_${timestamp}.dump.age"
  BACKUP_DUMP_FILE="$(mktemp /tmp/labsoft.XXXXXX.dump)"
  output="$LOCAL_DIR/$file_name"

  pg_dump --host=postgres --port=5432 --username=labsoft_owner --dbname=labsoft \
    --format=custom --file="$BACKUP_DUMP_FILE"
  age --recipients-file "$RECIPIENT_FILE" --output "$output" "$BACKUP_DUMP_FILE"
  if [[ ! -s "$output" ]] || [[ "$(head -n1 "$output")" != "age-encryption.org/v1" ]]; then
    echo "Encrypted backup output failed its age-format check." >&2
    return 1
  fi
  size="$(stat -c '%s' "$output")"

  for destination in "${BACKUP_REMOTES[@]}"; do
    remote_name="${destination%%:*}"
    if [[ ! "$remote_name" =~ ^[a-z0-9][a-z0-9_-]{0,62}$ ]]; then
      echo "Invalid rclone remote name in backup.conf: $remote_name" >&2
      failed=1
      continue
    fi

    ok=true
    error=
    if ! rclone --config "$RCLONE_CONFIG" copyto "$output" "$destination/$file_name" \
      --retries 5 --low-level-retries 10; then
      ok=false
      error="upload failed"
    else
      verification_dir="$(mktemp -d "$LOCAL_DIR/.verify.XXXXXX")"
      if ! ln "$output" "$verification_dir/$file_name"; then
        ok=false
        error="local verification setup failed"
      elif ! rclone --config "$RCLONE_CONFIG" check "$verification_dir" "$destination" \
        --include "$file_name" --one-way; then
        ok=false
        error="remote verification failed"
      fi
      rm -f "$verification_dir/$file_name"
      rmdir "$verification_dir"
    fi

    if ! report_status "$remote_name" "$ok" "$size" "$error" "$([[ "$ok" == true ]] && printf '%s' "$file_name")"; then
      failed=1
    fi

    if [[ "$ok" == true ]]; then
      if ! python3 /opt/labsoft/prune.py remote "$destination" "$RCLONE_CONFIG" \
        "$RETENTION_DAILY" "$RETENTION_WEEKLY" "$RETENTION_MONTHLY"; then
        failed=1
      fi
    else
      failed=1
    fi
  done

  if ! python3 /opt/labsoft/prune.py local "$LOCAL_DIR" "$LOCAL_KEEP"; then
    failed=1
  fi
  return "$failed"
}

restore_download() {
  local remote="$1" latest
  if [[ ! -s "$RCLONE_CONFIG" || ! -s "$IDENTITY_FILE" ]]; then
    echo "rclone configuration and the offline age identity must be available for a restore drill." >&2
    return 1
  fi

  latest="$(
    rclone --config "$RCLONE_CONFIG" lsf "$remote" --files-only |
      grep -E '^labsoft_[0-9]{8}_[0-9]{6}\.dump\.age$' |
      sort -r | head -n1 || true
  )"
  if [[ -z "$latest" ]]; then
    echo "No LabSoft backup found at remote $remote." >&2
    return 1
  fi

  local encrypted="$LOCAL_DIR/restore.dump.age"
  local restored="$LOCAL_DIR/restore.dump"
  rclone --config "$RCLONE_CONFIG" copyto "$remote/$latest" "$encrypted"
  age --decrypt --identity "$IDENTITY_FILE" --output "$restored" "$encrypted"
  if [[ ! -s "$restored" ]] || [[ "$(head -c 5 "$restored")" != "PGDMP" ]]; then
    echo "Restored dump failed its PostgreSQL custom-format integrity check." >&2
    return 1
  fi
  chmod 0600 "$restored"
  printf '%s\n' "$latest"
}

cleanup_restore() {
  rm -f "$LOCAL_DIR/restore.dump" "$LOCAL_DIR/restore.dump.age"
}

case "${1:-run}" in
  run)
    run_backup
    ;;
  restore-download)
    if (($# != 2)); then
      echo "Usage: backup.sh restore-download <rclone-remote:path>" >&2
      exit 2
    fi
    restore_download "$2"
    ;;
  cleanup-restore)
    cleanup_restore
    ;;
  *)
    echo "Usage: backup.sh [run|restore-download <rclone-remote:path>|cleanup-restore]" >&2
    exit 2
    ;;
esac
