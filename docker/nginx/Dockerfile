FROM alpine:3.25@sha256:deacde40308b959536d03736c06b3d40e090189155a25fe244ec5c606cf9dc2e

RUN apk upgrade --no-cache \
    && apk add --no-cache nginx=1.30.9-r0 \
    && ln -sf /dev/stdout /var/log/nginx/access.log \
    && ln -sf /dev/stderr /var/log/nginx/error.log

COPY default.conf /etc/nginx/http.d/default.conf

LABEL org.opencontainers.image.base.name="docker.io/library/alpine:3.25" \
      org.opencontainers.image.title="logonexus-nginx" \
      org.opencontainers.image.version="alpine3.25"

STOPSIGNAL SIGQUIT
EXPOSE 80
CMD ["nginx", "-g", "daemon off;"]
