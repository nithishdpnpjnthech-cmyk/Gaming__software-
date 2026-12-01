/** @type {import('tailwindcss').Config} */
export default {
  content: [
    "./index.html", "./operations.html",
    "./AdminDashboard/src/**/*.{ts,tsx}", "./shared-ui/src/**/*.{ts,tsx}",
    "./src/**/*.{js,ts,jsx,tsx}",
  ],
  darkMode: 'class',
  theme: {
    extend: {
      colors: {
        brand: {
          50: '#f0fdf4',
          500: '#10b981',
          600: '#059669',
          900: '#064e3b',
        }
      }
    },
  },
  plugins: [],
}
