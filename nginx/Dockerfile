# syntax=docker/dockerfile:1
# LabSoft web image: nginx + the built SPA (Guide 6.1). Build from the repository root:
#   docker build -f nginx/Dockerfile -t labsoft-web:<version> .
# nginx runs as the unprivileged "nginx" user (uid 101), so it listens on ports above 1024;
# compose maps the host's LAN port onto them.

FROM node:22.24.0-bookworm-slim AS spa
WORKDIR /src/frontend
COPY frontend/package.json frontend/package-lock.json ./
RUN --mount=type=secret,id=extra_ca,required=false \
    if [ -s /run/secrets/extra_ca ]; then export NODE_EXTRA_CA_CERTS=/run/secrets/extra_ca; fi; \
    npm ci --no-audit --no-fund
COPY frontend/ ./
RUN npm run build

FROM nginx:1.30.9-alpine AS runtime
RUN rm -f /etc/nginx/conf.d/*.conf /docker-entrypoint.d/*.sh /docker-entrypoint.d/*.envsh
COPY nginx/nginx.conf /etc/nginx/nginx.conf
COPY nginx/snippets/ /etc/nginx/snippets/
COPY nginx/conf.d/ /etc/nginx/conf.d/
COPY --from=spa /src/frontend/dist/ /usr/share/nginx/html/
RUN nginx -t
USER 101:101
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=5s --start-period=10s --retries=5 \
  CMD ["wget", "-q", "--spider", "http://127.0.0.1:8080/nginx-health"]
CMD ["nginx", "-g", "daemon off;"]
