FROM postgres:18.7-bookworm

RUN apt-get update \
 && apt-get install -y --no-install-recommends \
      age=1.1.1-1+b3 \
      curl=7.88.1-10+deb12u15 \
      python3=3.11.2-1+b1 \
      rclone=1.60.1+dfsg-2+b5 \
 && rm -rf /var/lib/apt/lists/* \
 && groupadd --system --gid 10001 labsoft \
 && useradd --system --uid 10001 --gid 10001 --no-create-home --shell /usr/sbin/nologin labsoft \
 && mkdir -p /opt/labsoft /etc/labsoft /var/lib/labsoft/backups \
 && chown -R 10001:10001 /var/lib/labsoft/backups

COPY ops/backup.sh ops/prune.py /opt/labsoft/
RUN chmod 0555 /opt/labsoft/backup.sh /opt/labsoft/prune.py

USER 10001:10001
WORKDIR /opt/labsoft
ENTRYPOINT ["/opt/labsoft/backup.sh"]
