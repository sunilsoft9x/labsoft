# syntax=docker/dockerfile:1
# LabSoft web image: nginx + the built SPA (Guide 6.1, 6.2). Build from the repository root:
#   docker build -f nginx/Dockerfile -t labsoft-web:<version> .
# nginx runs as the unprivileged "nginx" user (uid 101), so it listens on ports above 1024.
# 8081 is the tunnel listener (cloudflared only). The optional LAN listener (8443, plus the 8080
# redirect) is off by default and is published only by compose.lan.yaml.

FROM node:22.24.0-bookworm-slim AS spa
WORKDIR /src/frontend
COPY frontend/package.json frontend/package-lock.json ./
RUN --mount=type=secret,id=extra_ca,required=false \
    if [ -s /run/secrets/extra_ca ]; then export NODE_EXTRA_CA_CERTS=/run/secrets/extra_ca; fi; \
    npm ci --no-audit --no-fund
COPY frontend/ ./
# The Google web OAuth client ID is public (it appears in the page); compose passes GOOGLE_WEB_CLIENT_ID.
# Without it the login page shows a notice instead of the Google sign-in button.
ARG VITE_GOOGLE_CLIENT_ID=""
RUN VITE_GOOGLE_CLIENT_ID="$VITE_GOOGLE_CLIENT_ID" npm run build

# A throwaway certificate for the `nginx -t` build check only; never copied into the final image.
FROM postgres:18.7-bookworm AS testcert
RUN openssl req -x509 -nodes -newkey rsa:2048 -days 1 -subj "/CN=nginx-config-test.invalid" \
      -keyout /test.key -out /test.crt 2>/dev/null

FROM nginx:1.30.9-alpine AS runtime
RUN rm -f /etc/nginx/conf.d/*.conf /docker-entrypoint.d/*.sh /docker-entrypoint.d/*.envsh
COPY nginx/nginx.conf /etc/nginx/nginx.conf
COPY nginx/snippets/ /etc/nginx/snippets/
COPY nginx/conf.d/ /etc/nginx/conf.d/
COPY nginx/optional/ /etc/nginx/optional/
COPY --chmod=0755 nginx/entrypoint.sh /usr/local/bin/labsoft-nginx-entrypoint.sh
COPY --from=spa /src/frontend/dist/ /usr/share/nginx/html/
# Syntax check with the throwaway certificate, removed again in the same layer.
RUN --mount=type=bind,from=testcert,source=/,target=/mnt/testcert \
    cp /mnt/testcert/test.crt /mnt/testcert/test.key /etc/nginx/ \
 && /usr/local/bin/labsoft-nginx-entrypoint.sh test \
 && rm -f /etc/nginx/test.crt /etc/nginx/test.key /tmp/nginx_*.conf /tmp/nginx.pid
USER 101:101
EXPOSE 8080 8081 8443
HEALTHCHECK --interval=15s --timeout=5s --start-period=10s --retries=5 \
  CMD ["wget", "-q", "--spider", "http://127.0.0.1:8080/nginx-health"]
ENTRYPOINT ["/usr/local/bin/labsoft-nginx-entrypoint.sh"]
