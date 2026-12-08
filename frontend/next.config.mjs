/** API calls to /api/* are forwarded to the .NET backend, so the browser never needs CORS. */
const backend = process.env.BACKEND_URL || "http://localhost:5080";

/** @type {import('next').NextConfig} */
const nextConfig = {
  async rewrites() {
    return [{ source: "/api/:path*", destination: `${backend}/api/:path*` }];
  },
};
export default nextConfig;
