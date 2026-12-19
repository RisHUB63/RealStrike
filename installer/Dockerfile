# RealStrike install station: serves the Android APK to phones on the same Wi-Fi (page + QR code).
# The APK is NOT baked into the image; run.sh mounts it, so the image stays small and always serves your latest build.
FROM nginx:alpine
RUN apk add --no-cache libqrencode-tools
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY index.template.html /opt/index.template.html
COPY 40-make-page.sh /docker-entrypoint.d/40-make-page.sh
RUN chmod +x /docker-entrypoint.d/40-make-page.sh
EXPOSE 80
