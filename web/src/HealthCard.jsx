import { useEffect, useState } from "react";

// Calls GET /api/health (proxied by Vite to the C# API) and shows one row per check.
export default function HealthCard() {
  const [checks, setChecks] = useState(null);
  const [error, setError] = useState("");
  const [loading, setLoading] = useState(false);

  async function load() {
    setLoading(true);
    setError("");
    try {
      const res = await fetch("/api/health");
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      setChecks(await res.json());
    } catch (e) {
      setError(`Could not reach the API: ${e.message}`);
      setChecks(null);
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    load();
  }, []);

  return (
    <section style={styles.card}>
      <header style={styles.header}>
        <h2 style={{ margin: 0, fontSize: 18 }}>Environment health</h2>
        <button onClick={load} disabled={loading} style={styles.button}>
          {loading ? "Checking..." : "Re-run"}
        </button>
      </header>

      {error && <p style={{ color: "#b42318" }}>{error}</p>}
      {loading && !checks && <p>Running checks (this can take a few seconds)...</p>}

      {checks && (
        <ul style={styles.list}>
          {checks.map((c) => (
            <li key={c.name} style={styles.row}>
              <span style={{ ...styles.badge, ...(c.ok ? styles.pass : styles.fail) }}>
                {c.ok ? "PASS" : "FAIL"}
              </span>
              <strong style={{ minWidth: 100 }}>{c.name}</strong>
              <span style={{ color: "#555" }}>{c.detail}</span>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

const styles = {
  card: { border: "1px solid #ddd", borderRadius: 8, padding: 16, marginTop: 24 },
  header: { display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 12 },
  button: { padding: "4px 12px", cursor: "pointer" },
  list: { listStyle: "none", padding: 0, margin: 0 },
  row: { display: "flex", gap: 12, alignItems: "center", padding: "6px 0" },
  badge: { color: "#fff", borderRadius: 4, padding: "2px 8px", fontSize: 12, fontWeight: 600, minWidth: 40, textAlign: "center" },
  pass: { background: "#1a7f37" },
  fail: { background: "#b42318" },
};
