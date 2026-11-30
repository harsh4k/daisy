const { existsSync, readFileSync } = require("node:fs");
const { resolve } = require("node:path");

const projectIdPattern = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;

module.exports = ({ config }) => {
  const projectId = process.env.OLIVER_EAS_PROJECT_ID?.trim() ||
    config.extra?.eas?.projectId || process.env.EAS_BUILD_PROJECT_ID;
  const googleServicesFile = process.env.GOOGLE_SERVICES_JSON?.trim() ||
    config.android?.googleServicesFile ||
    (existsSync(resolve(__dirname, "google-services.json")) ? "./google-services.json" : undefined);
  const alertBuild = process.env.EAS_BUILD_PLATFORM === "android" &&
    process.env.EAS_BUILD_PROFILE === "android-alert-test";

  if (alertBuild && !projectId) throw new Error("Link Oliver to an Expo project for the Android alert test build.");
  if (projectId && !projectIdPattern.test(projectId)) throw new Error("The Expo project ID must be a UUID.");
  if (alertBuild && !googleServicesFile) throw new Error("Provide the Firebase Android config as GOOGLE_SERVICES_JSON.");
  if (googleServicesFile) checkFirebaseClient(googleServicesFile, config.android.package);

  return {
    ...config,
    ...(projectId && { extra: { ...config.extra, eas: { ...config.extra?.eas, projectId } } }),
    ...(googleServicesFile && { android: { ...config.android, googleServicesFile } }),
  };
};

function checkFirebaseClient(file, packageName) {
  let data;
  try {
    data = JSON.parse(readFileSync(resolve(__dirname, file), "utf8"));
  } catch {
    throw new Error("Couldn’t read the Firebase Android config. Check GOOGLE_SERVICES_JSON or google-services.json.");
  }
  if (!Array.isArray(data?.client) || !data.client.some(client =>
    client?.client_info?.android_client_info?.package_name === packageName)) {
    throw new Error(`The Firebase Android config has no client for ${packageName}.`);
  }
}
