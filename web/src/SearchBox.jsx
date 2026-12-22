import { useState } from "react";

// Calls GET /api/search (proxied by Vite to the C# API) and shows the matching ICD-10 codes.
// Uses Azure AI Search for now, because Postgres (the API's default mode) is not reachable from the office network.
const SEARCH_MODE = "azure-vector";

export default function SearchBox() {
  const [query, setQuery] = useState("");
  const [results, setResults] = useState(null); // null = nothing searched yet
  const [error, setError] = useState("");
  const [loading, setLoading] = useState(false);

  async function search(event) {
    event.preventDefault();
    const q = query.trim();
    if (!q) return;
    setLoading(true);
    setError("");
    setResults(null);
    try {
      const res = await fetch(`/api/search?q=${encodeURIComponent(q)}&k=5&mode=${SEARCH_MODE}`);
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      setResults(await res.json());
    } catch (e) {
      setError(`Search failed: ${e.message}`);
    } finally {
      setLoading(false);
    }
  }

  return (
    <section style={styles.card}>
      <h2 style={{ marginTop: 0, fontSize: 18 }}>Search ICD-10 codes</h2>
      <form onSubmit={search} style={styles.form}>
        <input
          type="text"
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          maxLength={300}
          placeholder="Describe a symptom or condition"
          aria-label="Search text"
          style={styles.input}
        />
        <button type="submit" disabled={loading || !query.trim()} style={styles.button}>
          {loading ? "Searching..." : "Search"}
        </button>
      </form>

      {error && <p role="alert" style={{ color: "#b42318" }}>{error}</p>}
      {results && results.length === 0 && <p>No results</p>}

      {results && results.length > 0 && (
        <table style={styles.table}>
          <thead>
            <tr>
              <th style={styles.cell}>Code</th>
              <th style={styles.cell}>Description</th>
              <th style={{ ...styles.cell, textAlign: "right" }}>Score</th>
            </tr>
          </thead>
          <tbody>
            {results.map((r) => (
              <tr key={r.code}>
                <td style={styles.cell}><strong>{r.code}</strong></td>
                <td style={styles.cell}>{r.description}</td>
                <td style={{ ...styles.cell, textAlign: "right" }}>{r.score.toFixed(2)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

const styles = {
  card: { border: "1px solid #ddd", borderRadius: 8, padding: 16, marginTop: 24 },
  form: { display: "flex", gap: 8 },
  input: { flex: 1, padding: "6px 10px", fontSize: 14 },
  button: { padding: "4px 12px", cursor: "pointer" },
  table: { width: "100%", borderCollapse: "collapse", marginTop: 16 },
  cell: { textAlign: "left", padding: "6px 8px", borderBottom: "1px solid #eee" },
};
