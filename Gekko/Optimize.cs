using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Gekko
{

    using System;
    //using alglib;    

    public class OptimizerOptions
    {
        public EOptimizeType type = EOptimizeType.Ras; //default
        public double toleranceAbsolute = 0.0001d;  //absolute
        public bool treatNaNAs0 = false;
        public int rasGrasMaxIterations = 10000; //shold be more than enough as a default
        public int rasGrasMinIterations = 0;
        public double epsilon = 0.0001d; //for hack 
        public bool strictExistence = false; //non-strict as default       
    }

    public enum EOptimizeType
    {
        Ras,
        Gras,
        Entropy,
        Entropy2003,
        SqDif,
        SqRel,
        DistDif,
        DistRel,
    }

    /// <summary>
    /// The cells to be balanced, in long format: one entry per existing cell, in any order (cell number k = 0, 1, 2, ...).
    /// Nothing here assumes 2 dimensions: pos[k] holds the cell's position in each dimension's name list (now {row, col}).
    /// Non-existing cells are simply not in the table, so they are never created.
    /// </summary>
    public class OptimizeCells
    {
        public List<MultidimElement> keys = new List<MultidimElement>(); //for writing results back
        public List<int[]> pos = new List<int[]>(); //e.g. {i, j}: index in rowNames and colNames
        public List<double> values = new List<double>();
        public Dictionary<MultidimElement, int> index = new Dictionary<MultidimElement, int>(); //key --> cell number

        public int Count { get { return values.Count; } }

        public void Add(MultidimElement key, int[] position, double value)
        {
            index.Add(key, values.Count);
            keys.Add(key);
            pos.Add(position);
            values.Add(value);
        }

        /// <summary>
        /// Dense ni x nj matrix, with 0 for non-existing cells. Only used for the methods that still work on dense matrices.
        /// </summary>
        public double[,] ToDense(int ni, int nj)
        {
            double[,] a = new double[ni, nj];
            for (int k = 0; k < Count; k++) a[pos[k][0], pos[k][1]] = values[k];
            return a;
        }

        /// <summary>
        /// Picks the values of the existing cells out of a dense ni x nj matrix.
        /// </summary>
        public double[] FromDense(double[,] a)
        {
            double[] x = new double[Count];
            for (int k = 0; k < Count; k++) x[k] = a[pos[k][0], pos[k][1]];
            return x;
        }
    }

    /// <summary>
    /// One linear constraint (one row in the constraint table): sum over n of coefficients[n] * x[cells[n]] = target.
    /// Row sums and col sums are constraints with all coefficients = 1.
    /// </summary>
    public class OptimizeConstraint
    {
        public string name = null; //for messages, e.g. "row 'a'"
        public List<int> cells = new List<int>(); //cell numbers in OptimizeCells
        public List<double> coefficients = new List<double>();
        public double target = 0d;
        public int dim = -1; //for sum constraints: the dimension they sum over (0 = row sums, 1 = col sums, ...). -1 for #constraints
    }

    /// <summary>
    /// An exogenized cell (for GRAS). The part factor * value of the cell is held fixed: it is subtracted from the targets
    /// before balancing, and added back afterwards. The rest, (1 - factor) * value, is balanced like any other cell.
    /// factor = 1 (default): the whole cell is fixed. factor = 0: no exogenization. Must be between 0 and 1.
    /// </summary>
    public class OptimizeExo
    {
        public int cell; //cell number in OptimizeCells
        public double factor = 1d;

        public OptimizeExo(int cell, double factor)
        {
            this.cell = cell;
            this.factor = factor;
        }
    }

    /// <summary>
    /// A weighted cell (for GRAS). The cell's term in the entropy distance is weight * |a| * theta(x/a), so in each GRAS step
    /// the cell is scaled by f^(1/weight) instead of f (more precisely: by exp(+/- size * lambda), with size =
    /// |coefficient|/weight). weight > 1: the cell moves less (weight 2 = half as much in log terms).
    /// weight &lt; 1: the cell moves more. Default 1. Must be > 0 (a weight going to infinity amounts to #exo).
    /// </summary>
    public class OptimizeWeight
    {
        public int cell; //cell number in OptimizeCells
        public double weight = 1d;

        public OptimizeWeight(int cell, double weight)
        {
            this.cell = cell;
            this.weight = weight;
        }
    }

    /// <summary>
    /// Outcome of a GRAS step, or of a GRAS run.
    /// </summary>
    public enum EGrasStatus
    {
        Ok,
        Infeasible, //a constraint has no terms with the same sign as its target, so it can never be met
        Diverged, //cells have grown to infinity (or NaN), so the constraints cannot all be met without changing signs
        InconsistentBlocks //the rows/cols fall into independent blocks, and in some block the row targets do not sum to the col targets
    }

    /// <summary>
    /// Options for the generic OptimizeGRAS().
    /// </summary>
    public class OptimizeGRASOptions
    {
        public int iterMin = 0; //minimum number of passes over all constraints before convergence is accepted
        public int iterMax = 10000; //maximum number of passes; if not converged by then, info.iterations = -1
        public double tol = 0.0001d; //absolute tolerance for the gaps (sum - target) of all constraints
    }

    /// <summary>
    /// Outcome and statistics of a GRAS run (the generic OptimizeGRAS()). The object is created there and passed down to the
    /// step methods, which set the status and update the Newton counters.
    /// </summary>
    public class OptimizeGRASInfo
    {
        public int iterations = -1; //passes over all constraints until convergence (error2 < tol), -1 if not converged (signals failure)
        public double error = double.NaN; //internal: largest abs gap in the last pass (working constraints, measured before each step). Only a cheap pre-test for convergence
        public double error2 = double.NaN; //the real error, reported as 'error': largest abs gap of the final cells (fixed parts included) in the constraints as given
        public int worst = -1; //constraint that failed (Infeasible/Diverged), otherwise the one with the largest gap (error2)
        public EGrasStatus status = EGrasStatus.Ok;
        public string blockProblems = null; //if status = InconsistentBlocks: description of the blocks whose totals do not match

        //Newton statistics (only constraints whose cells have different sizes |coefficient| / weight are solved with Newton)
        public long newtonSolves = 0; //number of constraint steps solved with Newton
        public long newtonSteps = 0; //total number of Newton steps (bisection steps included) in these
        public int newtonMaxSteps = 0; //largest number of Newton steps in one solve
        public long newtonUnsolved = 0; //solves that stopped without reaching the tolerance (max steps reached, or NaN)

        public double AvgNewtonSteps
        {
            get { return newtonSolves == 0 ? 0d : (double)newtonSteps / newtonSolves; }
        }

        /// <summary>
        /// For reporting, e.g. " (avg. Newton steps: 2.7 in 1234 solves, max 6)". Empty string if Newton was not used.
        /// </summary>
        public string NewtonText()
        {
            if (newtonSolves == 0) return "";
            string s = " (avg. Newton steps: " + AvgNewtonSteps.ToString("0.0") + " in " + newtonSolves + " solve" + (newtonSolves == 1 ? "" : "s") + ", max " + newtonMaxSteps;
            if (newtonUnsolved > 0) s += ", " + newtonUnsolved + " not solved within tolerance";
            return s + ")";
        }
    }

    class Optimize
    {

        public static IVariable Optimize1(GekkoTime t1, GekkoTime t2, IVariable input, IVariable rowSums, IVariable colSums, IVariable rowNames, IVariable colNames, IVariable other)
        {
            //Sets things up, before Optimize2() is called
            Series adjusted = input.DeepClone(0, null, null) as Series;
            if (adjusted == null) new Error("Expected series input as first argument");
            if (adjusted.dimensions == 0) new Error("Expected array-series as first argument");
            List<string> rowNames_list = Stringlist.GetListOfStringsFromIVariable(rowNames);
            List<string> colNames_list = Stringlist.GetListOfStringsFromIVariable(colNames);
            Series rowSums_series = O.ConvertToSeries(rowSums) as Series;
            if (rowSums_series.dimensions == 0) new Error("Expected series with row sums to be array-series");
            Series colSums_series = O.ConvertToSeries(colSums) as Series;
            if (colSums_series.dimensions == 0) new Error("Expected series with column sums to be array-series");

            OptimizerOptions o = new OptimizerOptions();
            List constraints = null;
            List weights = null;
            List exo = null;
            string hack = null;

            if (other != null)
            {
                //Options                
                if (other.Type() == EVariableType.Map)
                {
                    Map options_map = other as Map;

                    foreach (KeyValuePair<string, IVariable> kvp in options_map.storage)
                    {
                        if (G.Equal(kvp.Key, "%type"))
                        {
                            string s = O.ConvertToString(kvp.Value);
                            if (G.Equal(s, "ras")) o.type = EOptimizeType.Ras;
                            else if (G.Equal(s, "gras")) o.type = EOptimizeType.Gras;
                            else if (G.Equal(s, "entropy")) o.type = EOptimizeType.Entropy;
                            else if (G.Equal(s, "entropy2003")) o.type = EOptimizeType.Entropy2003;
                            else if (G.Equal(s, "sqdif")) o.type = EOptimizeType.SqDif;
                            else if (G.Equal(s, "sqrel")) o.type = EOptimizeType.SqRel;
                            else if (G.Equal(s, "distdif")) o.type = EOptimizeType.DistDif;
                            else if (G.Equal(s, "distrel")) o.type = EOptimizeType.DistRel;
                            else new Error("Expected type 'ras', 'gras', 'entropy', 'entropy2003', 'sqdif', 'sqrel', 'distdif' or 'distrel'");
                        }
                        else if (G.Equal(kvp.Key, "#constraints"))
                        {
                            constraints = kvp.Value as List;
                        }
                        else if (G.Equal(kvp.Key, "#weights"))
                        {
                            weights = kvp.Value as List;
                        }
                        else if (G.Equal(kvp.Key, "#exo"))
                        {
                            exo = kvp.Value as List;
                        }
                        else if (G.Equal(kvp.Key, "%tol"))
                        {
                            o.toleranceAbsolute = O.ConvertToVal(kvp.Value);
                        }
                        else if (G.Equal(kvp.Key, "%itermin"))
                        {
                            o.rasGrasMinIterations = O.ConvertToInt(kvp.Value);
                        }
                        else if (G.Equal(kvp.Key, "%itermax"))
                        {
                            o.rasGrasMaxIterations = O.ConvertToInt(kvp.Value);
                        }
                        else if (G.Equal(kvp.Key, "%strictMiss"))
                        {
                            //If 'yes', will set a missing internal cell to 0 if it does not exist
                            //Careful if using for instance sqdif etc that may move a 0 to a non-0.
                            o.strictExistence = Program.GetYesNoNullLocalOption(O.ConvertToString(kvp.Value)) == EYesNoNull.Yes;
                        }                        
                        else new Error("balance() function: did not recognize option '" + kvp.Key + "'");
                    }
                }
                else new Error("Expected map type for options");
            }

            foreach (GekkoTime t in new GekkoTimeIterator(t1, t2))
            {
                OptimizeCells cells = new OptimizeCells(); //one entry per existing cell (long format)
                double[] rowSums_array = new double[rowNames_list.Count];
                double[] colSums_array = new double[colNames_list.Count];

                for (int ni = 0; ni < rowNames_list.Count; ni++)
                {
                    string si = rowNames_list[ni];
                    for (int nj = 0; nj < colNames_list.Count; nj++)
                    {
                        string sj = colNames_list[nj];
                        double d = double.NaN;

                        MultidimElement m = new MultidimElement(new string[] { si, sj });
                        adjusted.dimensionsStorage.storage.TryGetValue(m, out IVariable iv);
                        Series ts = iv as Series;

                        if (ts != null)
                        {
                            d = ts.GetDataSimple(t);
                            if (G.IsNumericalError(d)) new Error("Input cell [" + si + "," + sj + "] has a missing value in period " + t);
                            cells.Add(m, new int[] { ni, nj }, d);
                        }
                        else if (!o.strictExistence && (o.type == EOptimizeType.Ras || o.type == EOptimizeType.Gras))
                        {
                            //Non-existing cell: it is not put in the table, so it works as a 0 that stays 0 (and is never created)
                        }
                        else
                        {
                            new Error("Could not extract input cell [" + si + "," + sj + "] in period " + t + ". For RAS/GRAS type, you may set %strictmiss = 'no' to circumvent this.");
                        }
                    }
                }

                for (int ni = 0; ni < rowNames_list.Count; ni++)
                {
                    string si = rowNames_list[ni];
                    rowSums_series.dimensionsStorage.storage.TryGetValue(new MultidimElement(new string[] { si }), out IVariable iv);
                    Series ts = iv as Series;
                    if (ts == null) new Error("Could not extract input rowtotal [" + si + "] in period " + t + ".");
                    double d = ts.GetDataSimple(t);
                    if (G.IsNumericalError(d)) new Error("Input rowtotal [" + si + "] has a missing value in period " + t);
                    rowSums_array[ni] = d;
                }

                for (int nj = 0; nj < colNames_list.Count; nj++)
                {
                    string sj = colNames_list[nj];
                    colSums_series.dimensionsStorage.storage.TryGetValue(new MultidimElement(new string[] { sj }), out IVariable iv);
                    Series ts = iv as Series;
                    if (ts == null) new Error("Could not extract input coltotal [" + sj + "] in period " + t + ".");
                    double d = ts.GetDataSimple(t);
                    if (G.IsNumericalError(d)) new Error("Input coltotal [" + sj + "] has a missing value in period " + t);
                    colSums_array[nj] = d;
                }

                double[] xResult = Optimize2(cells, rowSums_array, colSums_array, rowNames_list, colNames_list, constraints, weights, exo, t.ToString(), o);

                for (int k = 0; k < cells.Count; k++)
                {
                    //Only existing cells are in the table, so no new cells are introduced
                    (adjusted.dimensionsStorage.storage[cells.keys[k]] as Series).SetData(t, xResult[k]);
                }
            }
            return adjusted;
        }

        /// <summary>
        /// Returns the balanced values of the cells, in the same order as in 'cells'.
        /// </summary>
        public static double[] Optimize2(OptimizeCells cells, double[] rowSums, double[] colSums, List<string> rowNames, List<string> colNames, IVariable constraints3, IVariable weights3, IVariable exo3, string period, OptimizerOptions o)
        {
            int nWeights = 0;
            int nExo = 0;
            double[,] weights = null;
            int ni = rowNames.Count;
            int nj = colNames.Count;
            int nr = rowSums.Length; //rowTotals run over i
            int nc = colSums.Length; //colTotals run over j
            if (ni != nr) new Error("Cells have " + ni + " rows, row totals have " + nr + " rows");
            if (nj != nc) new Error("Cells have " + nj + " cols, col totals have " + nr + " cols");
            double toti = 0d; //sum of row sums
            double totj = 0d; //sum of col sums
            for (int k = 0; k < cells.Count; k++)
            {
                if (o.treatNaNAs0 && G.IsNumericalError(cells.values[k])) cells.values[k] = 0d;
            }
            for (int i = 0; i < ni; i++)
            {
                if (o.treatNaNAs0 && G.IsNumericalError(rowSums[i])) rowSums[i] = 0d;
                toti += rowSums[i];
                for (int j = 0; j < nj; j++)
                {
                    if (i == 0)
                    {
                        if (o.treatNaNAs0 && G.IsNumericalError(colSums[j])) colSums[j] = 0d;
                        totj += colSums[j];
                    }
                    //if (G.IsNumericalError(weights[i, j])) weights[i, j] = 1d;
                }
            }
            if (Math.Abs(toti - totj) > o.toleranceAbsolute) new Error("Row totals sum to " + toti + ", whereas column totals sum sum to " + totj + ", with abs difference " + Math.Abs(toti - totj) + ". Tolerance " + o.toleranceAbsolute + " exceeded, and the algorithm was not started due to non-meaningful input data (given the tolerance level).");

            if (o.type == EOptimizeType.Gras)
            {
                //GRAS works directly on the table of cells and a table of linear constraints (no dense matrix)
                //This is more efficient and lends itself more to dataframe input of cells
                return OptimizeGRAS(cells, rowSums, colSums, rowNames, colNames, constraints3, weights3, exo3, period, o);
            }

            double[,] a = cells.ToDense(ni, nj); //The other methods work on a dense matrix (non-existing cells are 0)

            int ONE = 1;
            int niPlusNj = ni + nj;
            int niPlusNjMinus1 = ni + nj - ONE; //dropping last constraing
            int niMultiplyNj = ni * nj;

            int nExtraConstraints = 0;
            List<double[]> storage1 = new List<double[]>();
            List<double> storage2 = new List<double>();
            List<double[]> storage1_exo = new List<double[]>();
            List<double> storage2_exo = new List<double>();

            double[] boundsFactor = G.CreateArrayDouble(niMultiplyNj, 1d); //only for 'ras' at the moment
            double[] boundsLower = new double[niMultiplyNj];
            double[] boundsUpper = new double[niMultiplyNj];

            for (int i = 0; i < ni; i++)
            {
                for (int j = 0; j < nj; j++)
                {
                    int k = i * nj + j;
                    double aij = a[i, j];
                    if (o.type == EOptimizeType.Entropy || o.type == EOptimizeType.Entropy2003)
                    {
                        //The entropy objectives contain log(x/a), so they are only defined when each cell keeps the sign of its
                        //start value. These bounds are their domain (the same problem as GRAS), not an extra restriction.
                        if (aij > 0)
                        {
                            boundsLower[k] = 1e-12 * aij; // Must stay positive (relative margin, so that a tiny start value is not below its bound)
                            boundsUpper[k] = double.PositiveInfinity;
                        }
                        else if (aij < 0)
                        {
                            boundsLower[k] = double.NegativeInfinity;
                            boundsUpper[k] = 1e-12 * aij; // Must stay negative
                        }
                        else
                        {
                            boundsLower[k] = 0;           // Structural zero (also non-existing cells): otherwise it is a free variable with no cost
                            boundsUpper[k] = 0;
                        }
                    }
                    else
                    {
                        boundsLower[k] = double.NegativeInfinity; // 1e-6; --> probably not much gain even if we say all cells must be positive
                        boundsUpper[k] = double.PositiveInfinity;
                    }
                }
            }

            Dictionary<int, bool> exos = new Dictionary<int, bool>();
            if (exo3 != null)
            {
                //These may in principle be inconsistent regarding the more "normal" constraints.
                //Using #exo = (('a', 'b'),) amounts to #weights = (('a', 'b', 1), io[a, b][2020]),)
                //if we are exogenizing that cell. So exo notation is much easier for this.                            
                List<IVariable> exo2 = O.ConvertToList(exo3);
                foreach (IVariable temp1 in exo2)
                {
                    //('a', 'b')
                    //nExo_OLD++;
                    List<IVariable> temp2 = O.ConvertToList(temp1);
                    if (temp2.Count < 2 || temp2.Count > 3)
                    {
                        new Error("Expected 2 or 3 elements regarding exo variables");
                    }
                    string s0 = O.ConvertToString(temp2[0]);
                    int i0 = rowNames.FindIndex(x => G.Equal(x, s0));
                    if (i0 < 0) new Error("Constraint: could not find '" + s0 + "' as row name");
                    string s1 = O.ConvertToString(temp2[1]);
                    int i1 = colNames.FindIndex(x => G.Equal(x, s1));
                    if (i1 < 0) new Error("Constraint: could not find '" + s1 + "' as col name");
                    int k = i0 * nj + i1;
                    boundsLower[k] = a[i0, i1];
                    boundsUpper[k] = a[i0, i1];
                    if (temp2.Count == 3)
                    {
                        if (o.type != EOptimizeType.Ras) new Error("#exo with factor only implemented for 'ras' and 'gras' at the moment");
                        double d = O.ConvertToVal(temp2[2]);
                        boundsFactor[k] = d;
                    }
                    //Here, we do not care if boundsFactor[k] == 0, even though it means no exogenization of any part of the cell
                    if (!exos.ContainsKey(k)) exos.Add(k, true);
                }
            }

            if (constraints3 != null)
            {
                List<IVariable> contraints2 = O.ConvertToList(constraints3);
                int counter = -1;
                foreach (IVariable temp1 in contraints2)
                {
                    //(('a', 'b'), ('a', 'c'), ('a', 'd', -2), 500)
                    counter++;
                    storage1.Add(new double[niMultiplyNj]);
                    storage2.Add(0d); //So if not indicated, is implicitly understood as 0!
                    List<IVariable> temp2 = O.ConvertToList(temp1);
                    int c = -1;
                    foreach (IVariable temp3 in temp2)
                    {
                        //('a', 'd', -2) or
                        //500
                        c++;
                        if (temp3.Type() == EVariableType.Val)
                        {
                            //check last
                            if (c != temp2.Count - 1) new Error("Expected value to be last element");
                            double d = O.ConvertToVal(temp3);
                            storage2[counter] = d;
                        }
                        else
                        {
                            List<IVariable> temp4 = O.ConvertToList(temp3);
                            string s0 = O.ConvertToString(temp4[0]);
                            int i0 = rowNames.IndexOf(s0);
                            if (i0 < 0) new Error("Constraint: could not find '" + s0 + "' as row name");
                            string s1 = O.ConvertToString(temp4[1]);
                            int i1 = colNames.IndexOf(s1);
                            if (i1 < 0) new Error("Constraint: could not find '" + s1 + "' as col name");
                            double d = 1d; //coefficient
                            if (temp4.Count == 2)
                            {
                                //ok
                            }
                            else if (temp4.Count == 3)
                            {
                                d = O.ConvertToVal(temp4[2]);
                            }
                            else new Error("Expected list with 2 or 3 elements");
                            storage1[counter][i0 * nj + i1] = d;
                        }
                    }
                }
                nExtraConstraints = counter + 1;
            }

            if (weights3 != null)
            {
                weights = new double[ni, nj];
                for (int i = 0; i < ni; i++)
                {
                    for (int j = 0; j < nj; j++)
                    {
                        weights[i, j] = 1d; //default
                    }
                }
                List<IVariable> weights2 = O.ConvertToList(weights3);
                foreach (IVariable temp1 in weights2)
                {
                    //('a', 'b', 2)
                    nWeights++;
                    List<IVariable> temp2 = O.ConvertToList(temp1);
                    if (temp2.Count != 3) new Error("Expected 3 elements regarding constraint");
                    string s0 = O.ConvertToString(temp2[0]);
                    int i0 = rowNames.FindIndex(x => G.Equal(x, s0));
                    if (i0 < 0) new Error("Constraint: could not find '" + s0 + "' as row name");
                    string s1 = O.ConvertToString(temp2[1]);
                    int i1 = colNames.FindIndex(x => G.Equal(x, s1));
                    if (i1 < 0) new Error("Constraint: could not find '" + s1 + "' as col name");
                    double d = O.ConvertToVal(temp2[2]);
                    weights[i0, i1] = d;
                }
            }

            double[,] constraints = new double[niPlusNjMinus1 + nExtraConstraints, niMultiplyNj + 1]; // +1 because it is a column wherein to put constants (if x[a,a]+x[a,b]=100, we put the 100 there)

            //Normal constraints
            for (int i = 0; i < nExtraConstraints; i++)
            {
                for (int j = 0; j < storage1[i].Length; j++)
                {
                    constraints[niPlusNjMinus1 + i, j] = storage1[i][j];
                }
                constraints[niPlusNjMinus1 + i, niMultiplyNj] = storage2[i];  //The constant column that is last
            }

            // row constraints
            for (int i = 0; i < ni; i++)
            {
                for (int j = 0; j < nj; j++) //dropping last col
                {
                    constraints[i, i * nj + j] = 1;
                }
                constraints[i, niMultiplyNj] = rowSums[i];
            }

            // column constraints
            for (int j = 0; j < nj - ONE; j++)
            {
                for (int i = 0; i < ni; i++)  //dropping last one
                {
                    constraints[ni + j, i * nj + j] = 1;
                }
                constraints[ni + j, niMultiplyNj] = colSums[j];
            }

            int[] constraintsType = new int[niPlusNjMinus1 + nExtraConstraints];
            for (int i = 0; i < niPlusNjMinus1; i++)
            {
                constraintsType[i] = 0; //equality
            }

            for (int i = 0; i < nExtraConstraints; i++)
            {
                constraintsType[niPlusNjMinus1 + i] = 0; //equality
            }

            double[,] xResult = null;

            if (o.type == EOptimizeType.Ras)
            {
                //GRAS is handled by OptimizeGRAS() above
                if (nExtraConstraints > 0) new Error("You cannot use constraints with RAS (but #exo is possible)");
                if (nWeights > 0) new Error("You cannot use weights with RAS (but #exo is possible)");                
                DateTime t3 = DateTime.Now;
                int iterations; double error;
                xResult = OptimizeRAS(a, rowSums, colSums, boundsLower, boundsUpper, boundsFactor, o.rasGrasMinIterations - 1, o.rasGrasMaxIterations - 1, o.toleranceAbsolute, out iterations, out error);
                string sExtra = null;
                if (exos.Count > 0) sExtra = " with " + exos.Count + " exogenization" + G.S(exos.Count);
                if (iterations == -1) new Error("Optimization " + period + " (" + o.type + ") failed on " + ni + "x" + nj + " cells" + sExtra + " using " + o.rasGrasMaxIterations + " iteration" + G.S(iterations) + " with error " + error.ToString("G8") + " in " + G.Seconds(t3));
                G.Writeln2("Optimized " + period + " (" + o.type + ") " + ni + "x" + nj + " cells" + sExtra + " using " + iterations + " iteration" + G.S(iterations) + " with error " + error.ToString("G8") + " in " + G.Seconds(t3));
            }
            else
            {
                double[] x1d = new double[niMultiplyNj];
                for (int i = 0; i < ni; i++)
                {
                    for (int j = 0; j < nj; j++)
                    {
                        x1d[i * nj + j] = a[i, j];
                    }
                }

                alglib.minbleicstate state;
                alglib.minbleicreport rep;
                alglib.minbleiccreate(x1d, out state);
                alglib.minbleicsetbc(state, boundsLower, boundsUpper); //limits, similar to GAMS lower and upper.
                alglib.minbleicsetlc(state, constraints, constraintsType); //0 means exact, <= or >= are possible.
                alglib.minbleicsetcond(state, 1e-10, 0, 0, 0);
                DateTime t2 = DateTime.Now;
                alglib.minbleicoptimize(state, F, null, null);
                alglib.minbleicresults(state, out x1d, out rep);

                string sExtra = null;
                if (nExtraConstraints > 0 && nWeights == 0) sExtra = " with " + nExtraConstraints + " constraint" + G.S(nExtraConstraints);
                else if (nExtraConstraints == 0 && nWeights > 0) sExtra = " with " + nWeights + " weight" + G.S(nWeights);
                else if (nExtraConstraints > 0 && nWeights > 0) sExtra = " with " + nExtraConstraints + " constraint" + G.S(nExtraConstraints) + " and " + nWeights + " weight" + G.S(nWeights);

                string s = null;
                if (rep.terminationtype == -7) s = "Gradient verification failed. See MinBLEICSetGradientCheck() for more information";
                else if (rep.terminationtype == -3) s = "Inconsistent constraints. Feasible point is either nonexistent or too hard to find. Try to restart optimizer with better initial approximation";
                else if (rep.terminationtype == 1) s = "Relative function improvement is no more than EpsF";
                else if (rep.terminationtype == 2) s = "Relative step is no more than EpsX";
                else if (rep.terminationtype == 4) s = "Gradient norm is no more than EpsG";
                else if (rep.terminationtype == 5) s = "MaxIts steps was taken";
                else if (rep.terminationtype == 7) s = "Stringent stopping conditions, no further improvement";

                //7 is probably bad...
                if (rep.terminationtype == 1 || rep.terminationtype == 2 || rep.terminationtype == 4 || rep.terminationtype == 7)
                {
                    G.Writeln2("Optimized " + period + " (" + o.type + ") " + ni + "x" + nj + " cells" + sExtra + " using " + rep.iterationscount + " iteration" + G.S(rep.iterationscount) + " in " + G.Seconds(t2) + ", termination type '" + s + "'.");
                }
                else
                {
                    string s2 = null;
                    if (s != null) s2 = "Solver message: " + s;
                    new Error("Optimization " + period + " (" + o.type + ") failed on " + ni + "x" + nj + " cells" + sExtra + " using " + rep.iterationscount + " iteration" + G.S(rep.iterationscount) + " in " + G.Seconds(t2) + ". " + s2 + ". Termination type '" + s + "'.");
                }

                xResult = new double[ni, nj];
                for (int k = 0; k < x1d.Length; k++)
                {
                    int i = k / nj;
                    int j = k % nj;
                    xResult[i, j] = x1d[k];
                }
            }

            return cells.FromDense(xResult);

            void F(double[] x, ref double f, double[] g, object obj)
            {
                f = 0;
                for (int i = 0; i < ni; i++)
                {
                    for (int j = 0; j < nj; j++)
                    {
                        int k = i * nj + j;
                        double xij = x[k];
                        double aij = a[i, j];
                        double ratio = xij / aij;

                        if (aij == 0)
                        {
                            g[k] = 0;
                            continue;
                        }

                        if (ratio <= 0)
                        {
                            ratio = 1e-15; //Solver may have been overshooting beyound plus minus boundary
                        }

                        double lratio = Math.Log(ratio);

                        if (o.type == EOptimizeType.Entropy)
                        {
                            //2013 paper (note)
                            //Seems to give the same as RAS, and the same as (false), for positive cells.
                            if (weights == null)
                            {
                                //Temurshoev, Miller, and Bouwmeester (2013): "A Note on the GRAS Method"
                                //abs(xij) * log(xij/aij) --> abs(aij) * (xij/aij log(xij/aij) - xij/aij + 1)
                                //So for aij > 0 it reduces to:                                    
                                //xij log(xij / aij) - xij + aij
                                //The last 2 terms tend to cancel out in RAS procedure.                                    
                                f += Math.Abs(aij) * Theta(ratio);
                                g[k] = Math.Sign(aij) * Thetadiff(ratio);
                            }
                            else
                            {
                                //NOTE (likely bug): with weights, the abs(aij) factor is dropped from the objective, and the gradient
                                //does not match the objective. The derivative of weights[i, j] * Theta(xij / aij) with respect to xij
                                //is weights[i, j] * Thetadiff(ratio) / aij, not weights[i, j] * Thetadiff(ratio). So the solver gets
                                //an inconsistent gradient (unless abs(aij) = 1), and setting all weights = 1 does not give the same
                                //result as no weights. Probably intended, consistent with the unweighted case above (a weight w then
                                //works like an exponent 1/w on the factor the cell would otherwise get, x/a = m^(1/w)):
                                //WAS: before bugfix:
                                //f += weights[i, j] * Theta(ratio);
                                //g[k] = weights[i, j] * Thetadiff(ratio);
                                f += weights[i, j] * Math.Abs(aij) * Theta(ratio);
                                g[k] = weights[i, j] * Math.Sign(aij) * Thetadiff(ratio);
                            }
                        }
                        else if (o.type == EOptimizeType.Entropy2003)
                        {
                            //2003 paper
                            if (weights == null)
                            {
                                //Without weights
                                f += Math.Abs(xij) * lratio; //Note: it sees taking abs(xij) is the GRAS modification. Regarding log, cells should never be able to cross the plus/minus boundary.
                                g[k] = Math.Sign(xij) * (lratio + 1d);
                            }
                            else
                            {
                                //With weights. Note: weights are always > 0.
                                f += weights[i, j] * Math.Abs(xij) * lratio;
                                g[k] = weights[i, j] * Math.Sign(xij) * (lratio + 1d);
                            }
                        }
                        else if (o.type == EOptimizeType.SqDif)
                        {
                            double dif = xij - aij;
                            if (weights == null)
                            {
                                f += dif * dif;
                                g[k] = 2d * dif;
                            }
                            else
                            {
                                f += weights[i, j] * dif * dif;
                                g[k] = 2d * weights[i, j] * dif;
                            }
                        }
                        else if (o.type == EOptimizeType.SqRel)
                        {
                            double diff = xij - aij;
                            double a2 = aij * aij;

                            if (weights == null)
                            {
                                f += (diff * diff) / a2;
                                g[k] = (2 * diff) / a2;
                            }
                            else
                            {
                                f += weights[i, j] * (diff * diff) / a2;
                                g[k] = weights[i, j] * (2 * diff) / a2;
                            }
                        }
                        else if (o.type == EOptimizeType.DistDif)
                        {
                            double dif = xij - aij;
                            if (weights == null)
                            {
                                f += Math.Abs(dif);
                                if (dif == 0d) g[k] = 0d; //hack
                                else g[k] = Math.Sign(dif);
                            }
                            else
                            {
                                f += weights[i, j] * Math.Abs(dif);
                                if (dif == 0d) g[k] = 0d; //hack
                                else g[k] = weights[i, j] * Math.Sign(dif);
                            }
                        }
                        else if (o.type == EOptimizeType.DistRel)
                        {
                            double dif = xij - aij;
                            double absA = Math.Abs(aij);
                            if (weights == null)
                            {
                                if (absA != 0d)
                                {
                                    f += Math.Abs(dif) / absA;
                                    g[k] = Math.Sign(dif) / absA;
                                }
                                else
                                {
                                    g[k] = 0d; //hack
                                }
                            }
                            else
                            {
                                if (absA != 0d)
                                {
                                    f += weights[i, j] * Math.Abs(dif) / absA;
                                    g[k] = weights[i, j] * Math.Sign(dif) / absA;
                                }
                                else
                                {
                                    g[k] = 0d; //hack
                                }
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// GRAS on the table of cells, with a table of linear constraints (one constraint per row): first the col sums, then the
        /// row sums, then the #constraints. Exogenized cells (#exo, optionally with a factor) are passed on as a list of
        /// OptimizeExo, and handled inside the generic OptimizeGRAS(). Apart from building the row/col sums and finding a cell
        /// by (row, col), nothing here assumes 2 dimensions.
        /// </summary>
        private static double[] OptimizeGRAS(OptimizeCells cells, double[] rowSums, double[] colSums, List<string> rowNames, List<string> colNames, IVariable constraints3, IVariable weights3, IVariable exo3, string period, OptimizerOptions o)
        {
            //
            // This is a setup method to call the other more generic OptimizeGRAS
            //

            int ni = rowNames.Count;
            int nj = colNames.Count;

            double[] x = cells.values.ToArray();

            List<OptimizeConstraint> constraints = new List<OptimizeConstraint>();
            AddSumConstraints(constraints, cells, 1, colNames, colSums, "col"); //col sums (dimension 1) --> we take cols first, to emulate the Gauss GRAS program
            AddSumConstraints(constraints, cells, 0, rowNames, rowSums, "row"); //row sums (dimension 0)            

            int nExtraConstraints = 0;
            if (constraints3 != null)
            {
                foreach (IVariable temp1 in O.ConvertToList(constraints3))
                {
                    //(('a', 'b'), ('a', 'c'), ('a', 'd', -2), 500)
                    Dictionary<int, double> coefficients = new Dictionary<int, double>(); //cell number --> coefficient (a cell may be mentioned more than once)
                    double target = 0d; //So if not indicated, is implicitly understood as 0!
                    List<IVariable> temp2 = O.ConvertToList(temp1);
                    int c = -1;
                    foreach (IVariable temp3 in temp2)
                    {
                        //('a', 'd', -2) or
                        //500
                        c++;
                        if (temp3.Type() == EVariableType.Val)
                        {
                            if (c != temp2.Count - 1) new Error("Expected value to be last element");
                            target = O.ConvertToVal(temp3);
                        }
                        else
                        {
                            List<IVariable> temp4 = O.ConvertToList(temp3);
                            if (temp4.Count != 2 && temp4.Count != 3) new Error("Expected list with 2 or 3 elements");
                            double d = 1d; //coefficient
                            if (temp4.Count == 3) d = O.ConvertToVal(temp4[2]);
                            int k = FindCell(cells, rowNames, colNames, temp4, "Constraint");
                            if (k < 0) continue; //a non-existing cell is 0 and stays 0, so it does not matter
                            coefficients.TryGetValue(k, out double d0);
                            coefficients[k] = d0 + d;
                        }
                    }
                    OptimizeConstraint constraint = new OptimizeConstraint();
                    constraint.name = "constraint #" + (nExtraConstraints + 1);
                    constraint.target = target;
                    foreach (KeyValuePair<int, double> kvp in coefficients)
                    {
                        if (kvp.Value == 0d) continue; //coefficient 0: the cell is not part of the constraint
                        constraint.cells.Add(kvp.Key);
                        constraint.coefficients.Add(kvp.Value);
                    }
                    constraints.Add(constraint);
                    nExtraConstraints++;
                }
            }

            List<OptimizeExo> exo = new List<OptimizeExo>();
            if (exo3 != null)
            {
                foreach (IVariable temp1 in O.ConvertToList(exo3))
                {
                    //('a', 'b') or ('a', 'b', 0.5)
                    List<IVariable> temp2 = O.ConvertToList(temp1);
                    if (temp2.Count < 2 || temp2.Count > 3) new Error("Expected 2 or 3 elements regarding exo variables");
                    double factor = 1d; //default: the whole cell is fixed
                    if (temp2.Count == 3) factor = O.ConvertToVal(temp2[2]);
                    int k = FindCell(cells, rowNames, colNames, temp2, "#exo");
                    if (k >= 0) exo.Add(new OptimizeExo(k, factor)); //a non-existing cell is 0 and stays 0 anyway
                }
            }
            int nExo = exo.Count(e => e.factor > 0d);
            int nExoPartial = exo.Count(e => e.factor > 0d && e.factor < 1d);

            List<OptimizeWeight> weights = new List<OptimizeWeight>();
            if (weights3 != null)
            {
                foreach (IVariable temp1 in O.ConvertToList(weights3))
                {
                    //('a', 'b', 2)
                    List<IVariable> temp2 = O.ConvertToList(temp1);
                    if (temp2.Count != 3) new Error("Expected 3 elements regarding weights, for instance ('a', 'b', 2)");
                    double weight = O.ConvertToVal(temp2[2]);
                    int k = FindCell(cells, rowNames, colNames, temp2, "#weights");
                    if (k >= 0) weights.Add(new OptimizeWeight(k, weight)); //a non-existing cell is 0 and stays 0 anyway
                }
            }
            int nWeights = weights.Count(w => w.weight != 1d);

            DateTime t3 = DateTime.Now;
            OptimizeGRASOptions options = new OptimizeGRASOptions();
            options.iterMin = o.rasGrasMinIterations - 1;
            options.iterMax = o.rasGrasMaxIterations - 1;
            options.tol = o.toleranceAbsolute;
            OptimizeGRASInfo info;
            double[] xResult = OptimizeGRAS(x, constraints, exo, weights, options, out info);
            string sExtra = null;
            if (nExtraConstraints > 0) sExtra += " with " + nExtraConstraints + " constraint" + G.S(nExtraConstraints);
            if (nExo > 0) sExtra += (sExtra == null ? " with " : " and ") + nExo + " exogenization" + G.S(nExo) + (nExoPartial > 0 ? " (" + nExoPartial + " partial)" : "");
            if (nWeights > 0) sExtra += (sExtra == null ? " with " : " and ") + nWeights + " weight" + G.S(nWeights);
            sExtra += info.NewtonText(); //empty if Newton was not used
            if (info.status == EGrasStatus.Infeasible)
            {
                OptimizeConstraint bad = constraints[info.worst];
                new Error("Optimization " + period + " (" + o.type + ") failed on " + ni + "x" + nj + " cells" + sExtra + ": " + bad.name + " cannot reach its target " + bad.target.ToString("G8") + ", because " + (nExo > 0 ? "after subtracting the fixed (#exo) parts, " : "") + "it has no terms (coefficient * cell) with the same sign as what is left of the target, and GRAS never changes the sign of a cell. Its sum is " + GRASSum(xResult, bad).ToString("G8") + ".");
            }
            if (info.status == EGrasStatus.Diverged)
            {
                new Error("Optimization " + period + " (" + o.type + ") failed on " + ni + "x" + nj + " cells" + sExtra + ": the cells in " + constraints[info.worst].name + " grew without bound (overflow). The constraints probably cannot all be met without changing the sign of some cells, or they contradict each other.");
            }
            if (info.status == EGrasStatus.InconsistentBlocks)
            {
                new Error("Optimization " + period + " (" + o.type + ") failed on " + ni + "x" + nj + " cells" + sExtra + ": " + info.blockProblems);
            }
            if (info.iterations == -1) new Error("Optimization " + period + " (" + o.type + ") failed on " + ni + "x" + nj + " cells" + sExtra + " using " + o.rasGrasMaxIterations + " iteration" + G.S(o.rasGrasMaxIterations) + " with error " + info.error2.ToString("G8") + " (largest gap in " + constraints[info.worst].name + ") in " + G.Seconds(t3));
            G.Writeln2("Optimized " + period + " (" + o.type + ") " + ni + "x" + nj + " cells" + sExtra + " using " + info.iterations + " iteration" + G.S(info.iterations) + " with error " + info.error2.ToString("G8") + " in " + G.Seconds(t3));
            return xResult;
        }

        /// <summary>
        /// Adds one sum constraint per element in dimension 'dim' (dim = 0: row sums, dim = 1: col sums, and later
        /// possibly more dimensions), with coefficient 1 on each cell.
        /// </summary>
        private static void AddSumConstraints(List<OptimizeConstraint> constraints, OptimizeCells cells, int dim, List<string> names, double[] sums, string label)
        {
            OptimizeConstraint[] temp = new OptimizeConstraint[sums.Length];
            for (int i = 0; i < sums.Length; i++)
            {
                temp[i] = new OptimizeConstraint();
                temp[i].name = label + " '" + names[i] + "'";
                temp[i].target = sums[i];
                temp[i].dim = dim;
            }
            for (int k = 0; k < cells.Count; k++)
            {
                OptimizeConstraint constraint = temp[cells.pos[k][dim]];
                constraint.cells.Add(k);
                constraint.coefficients.Add(1d);
            }
            constraints.AddRange(temp);
        }

        /// <summary>
        /// Finds the cell number of ('row', 'col', ...) in the table, or -1 if the cell does not exist (a non-existing cell is 0).
        /// </summary>
        private static int FindCell(OptimizeCells cells, List<string> rowNames, List<string> colNames, List<IVariable> element, string what)
        {
            string s0 = O.ConvertToString(element[0]);
            int i0 = rowNames.FindIndex(x => G.Equal(x, s0));
            if (i0 < 0) new Error(what + ": could not find '" + s0 + "' as row name");
            string s1 = O.ConvertToString(element[1]);
            int i1 = colNames.FindIndex(x => G.Equal(x, s1));
            if (i1 < 0) new Error(what + ": could not find '" + s1 + "' as col name");
            int k;
            if (cells.index.TryGetValue(new MultidimElement(new string[] { rowNames[i0], colNames[i1] }), out k)) return k;
            return -1;
        }

        static double[,] OptimizeRAS(double[,] a, double[] r, double[] c, double[] boundsLower, double[] boundsUpper, double[] boundsFactor, int iterMin, int iterMax, double tol, out int iterations, out double max)
        {
            iterations = -1; //signals failure
            int ni = a.GetLength(0);
            int nj = a.GetLength(1);

            double[] r2 = (double[])r.Clone();
            double[] c2 = (double[])c.Clone();
            double[,] x = (double[,])a.Clone();

            double[,] exo = Bounds2Exo(boundsLower, boundsUpper, boundsFactor, ni, nj);
            ExoRemove(true, x, r2, c2, exo, ni, nj);

            max = double.NaN;
            for (int iter = 0; iter < iterMax; iter++)
            {
                RasScaleRows(x, r2, ni, nj);
                RasScaleCols(x, c2, ni, nj);
                max = RasErrors(x, r2, c2, ni, nj);
                if (max < tol && iter >= iterMin)
                {
                    iterations = iter + 1;
                    break;
                }
            }

            ExoRemove(false, x, null, null, exo, ni, nj);

            return x;
        }

        /// <summary>
        /// GRAS on a table of cells x and a list of linear constraints, taking one constraint at a time. Each constraint gets a
        /// factor f > 0: cells whose term (coefficient * cell) has the same sign as the target are multiplied by f, cells whose term
        /// has the opposite sign are divided by f, so that the constraint holds. Signs never change, and zeros stay zero.
        /// For row and col sums this is standard GRAS (closed-form factor). For a constraint whose cells have different sizes
        /// (|coefficient| / weight), the closed form is not the exact minimum entropy step, so such constraints get the exact
        /// step from a small Newton solver instead, see GRASPreciseStep().
        /// exo (may be null): exogenized cells. For each, the part factor * x0 is held fixed, and only the rest is balanced.
        /// The constraints given are not changed: the fixed parts are subtracted from the targets in a working copy.
        /// info: the outcome (iterations, errors, status, ...) and Newton statistics, see OptimizeGRASInfo. info.error2 and
        /// info.worst refer to the final cells (fixed parts included) and the constraints as given.
        /// options: iterMin, iterMax and tol, see OptimizeGRASOptions.
        /// Convergence: info.error2 &lt; tol. As a cheap pre-test, info.error (the gaps seen during the pass, before each step)
        /// must be &lt; tol first; only then is error2 computed (one extra sweep over the constraints). info.blockProblems: if
        /// status = InconsistentBlocks, a description of the blocks whose totals do not match (see GRASCheckBlocks()). The
        /// block check is done before iterating, and again if the run does not converge.
        /// weights (may be null): weighted cells, minimizing sum(weight * |a| * theta(x/a)). In each step a cell is scaled
        /// by exp(+/- size * lambda), with size = |coefficient| / weight (see GRASSize()).
        /// </summary>
        static double[] OptimizeGRAS(double[] x0, List<OptimizeConstraint> constraints, List<OptimizeExo> exo, List<OptimizeWeight> weights, OptimizeGRASOptions options, out OptimizeGRASInfo info)
        {
            //
            // This is the 'real' generic GRAS algorithm.
            //
            info = new OptimizeGRASInfo(); //iterations = -1 (failure) until converged, status = Ok
            double[] x = (double[])x0.Clone();

            //Weights per cell (cellWeights[k] = 1 if not given). Stays null if no weights are given, which is the same as all weights = 1.
            double[] cellWeights = null;
            if (weights != null && weights.Count > 0)
            {
                cellWeights = new double[x.Length];
                for (int k = 0; k < cellWeights.Length; k++) cellWeights[k] = 1d;
                Dictionary<int, double> given = new Dictionary<int, double>(); //to catch a cell that is weighted twice
                foreach (OptimizeWeight ow in weights)
                {
                    if (G.IsNumericalError(ow.weight) || ow.weight <= 0d) new Error("#weights: a weight must be > 0 (and not missing or infinite), got " + ow.weight);
                    double existing;
                    if (given.TryGetValue(ow.cell, out existing))
                    {
                        if (existing != ow.weight) new Error("The same cell is weighted twice in #weights, with different weights (" + existing + " and " + ow.weight + ")");
                        continue;
                    }
                    given.Add(ow.cell, ow.weight);
                    cellWeights[ow.cell] = ow.weight;
                }
            }

            //Exogenized cells: fixedPart[k] = factor * x0[k] is held fixed, and x[k] = x0[k] - fixedPart[k] is balanced.
            //A fully exogenized cell (factor = 1) has nothing left to balance, so it is left out of the working constraints.
            double[] fixedPart = null; //stays null if nothing is exogenized
            HashSet<int> fullyExo = new HashSet<int>();
            if (exo != null && exo.Count > 0)
            {
                fixedPart = new double[x.Length];
                Dictionary<int, double> factors = new Dictionary<int, double>(); //to catch a cell that is exogenized twice
                foreach (OptimizeExo e in exo)
                {
                    if (G.IsNumericalError(e.factor) || e.factor < 0d || e.factor > 1d) new Error("#exo factor must be between 0 and 1, got " + e.factor);
                    double existing;
                    if (factors.TryGetValue(e.cell, out existing))
                    {
                        if (existing != e.factor) new Error("The same cell is exogenized twice in #exo, with different factors (" + existing + " and " + e.factor + ")");
                        continue;
                    }
                    factors.Add(e.cell, e.factor);
                    if (e.factor == 0d) continue; //no exogenization
                    fixedPart[e.cell] = e.factor * x0[e.cell];
                    x[e.cell] = x0[e.cell] - fixedPart[e.cell]; //the free part (0 if factor = 1)
                    if (e.factor == 1d) fullyExo.Add(e.cell);
                }
            }

            List<OptimizeConstraint> work = constraints; //working constraints, with the fixed parts subtracted from the targets
            if (fixedPart != null)
            {
                work = new List<OptimizeConstraint>();
                foreach (OptimizeConstraint constraint in constraints)
                {
                    OptimizeConstraint w = new OptimizeConstraint();
                    w.name = constraint.name;
                    w.target = constraint.target;
                    w.dim = constraint.dim;
                    for (int n = 0; n < constraint.cells.Count; n++)
                    {
                        int k = constraint.cells[n];
                        w.target -= constraint.coefficients[n] * fixedPart[k]; //fixedPart is 0 for cells that are not exogenized
                        if (fullyExo.Contains(k)) continue;
                        w.cells.Add(k);
                        w.coefficients.Add(constraint.coefficients[n]);
                    }
                    work.Add(w);
                }
            }

            //Blocks whose totals do not match, seen already in the start values: no point in iterating
            info.blockProblems = GRASCheckBlocks(x, work, options);
            if (info.blockProblems != null) info.status = EGrasStatus.InconsistentBlocks;

            for (int iter = 0; info.status == EGrasStatus.Ok && iter < options.iterMax; iter++)
            {
                double error = 0d;
                for (int c = 0; c < work.Count; c++)
                {
                    double gap = GRASScaleConstraint(x, work[c], cellWeights, options, info);
                    if (info.status != EGrasStatus.Ok)
                    {
                        info.worst = c;
                        break;
                    }
                    error = Math.Max(error, Math.Abs(gap));
                }
                info.error = error;
                if (info.status != EGrasStatus.Ok) break; //no point in going on
                if (error < options.tol && iter >= options.iterMin)
                {
                    //The cheap test passed (gaps seen during the pass, before each step). Now the real test: the gaps after the
                    //pass, in the constraints as given, with the fixed parts included. This gives exactly the same numbers as
                    //error2 computed below, after the fixed parts are added back.
                    int largestNow;
                    info.error2 = GRASMaxGap(x, fixedPart, constraints, out largestNow);
                    if (info.error2 < options.tol)
                    {
                        info.iterations = iter + 1;
                        break;
                    }
                }
            }

            if (info.iterations == -1 && info.status == EGrasStatus.Ok)
            {
                //Not converged: check the blocks again with the current cells, where rows/cols with a zero target may have been
                //set to 0 during the run, which can split a block into smaller blocks whose totals do not match
                info.blockProblems = GRASCheckBlocks(x, work, options);
                if (info.blockProblems != null) info.status = EGrasStatus.InconsistentBlocks;
            }

            if (fixedPart != null)
            {
                for (int k = 0; k < x.Length; k++) x[k] += fixedPart[k]; //add the fixed parts back
            }

            int largest;
            info.error2 = GRASMaxGap(x, null, constraints, out largest); //fixed parts are included in x now
            if (info.status == EGrasStatus.Ok || info.status == EGrasStatus.InconsistentBlocks) info.worst = largest;
            return x;
        }

        /// <summary>
        /// Connected-components check (as in the Python GRAS package). Sum constraints (rows, cols, ...) that are linked through
        /// non-zero cells form blocks: each block is a separate balancing problem, because its cells only appear in the block's
        /// own sum constraints. So within each block, the targets of each dimension must add up to the same (row targets = col
        /// targets). This is a necessary condition for a solution, also with #constraints (which can only restrict the cells
        /// further), but not a sufficient one. #constraints (dim = -1) are not part of the blocks. Zero cells link nothing,
        /// since GRAS keeps zeros at zero. Finding the blocks is exact, using union-find (roughly linear in the number of cells).
        /// A block is reported if its dimension sums differ by more than tol times its number of sum constraints (each of
        /// them is only met within tol). Returns a description of the inconsistent blocks, or null if there are none.
        /// </summary>
        private static string GRASCheckBlocks(double[] x, List<OptimizeConstraint> constraints, OptimizeGRASOptions options)
        {
            double tol = options.tol;
            int n = constraints.Count;
            int[] parent = new int[n];
            for (int c = 0; c < n; c++) parent[c] = c;
            int Find(int node)
            {
                while (parent[node] != node)
                {
                    parent[node] = parent[parent[node]]; //path halving
                    node = parent[node];
                }
                return node;
            }

            int[] firstSeen = new int[x.Length]; //for each cell: the first sum constraint it was seen in (-1: none yet)
            for (int k = 0; k < x.Length; k++) firstSeen[k] = -1;
            for (int c = 0; c < n; c++)
            {
                if (constraints[c].dim < 0) continue; //#constraints are not part of the blocks
                foreach (int k in constraints[c].cells)
                {
                    if (x[k] == 0d) continue; //a zero cell links nothing
                    if (firstSeen[k] == -1) firstSeen[k] = c;
                    else parent[Find(c)] = Find(firstSeen[k]); //the cell links its row and its col (and so on)
                }
            }

            //Per block: the sum of the targets in each dimension, and the names of its sum constraints
            List<int> roots = new List<int>(); //blocks in order of first appearance, so that messages are stable
            Dictionary<int, Dictionary<int, double>> sums = new Dictionary<int, Dictionary<int, double>>();
            Dictionary<int, List<string>> names = new Dictionary<int, List<string>>();
            SortedDictionary<int, string> dimLabels = new SortedDictionary<int, string>(); //e.g. 0 --> "row", from the names "row 'a'"
            for (int c = 0; c < n; c++)
            {
                OptimizeConstraint constraint = constraints[c];
                if (constraint.dim < 0) continue;
                int root = Find(c);
                if (!sums.ContainsKey(root))
                {
                    roots.Add(root);
                    sums.Add(root, new Dictionary<int, double>());
                    names.Add(root, new List<string>());
                }
                sums[root].TryGetValue(constraint.dim, out double s);
                sums[root][constraint.dim] = s + constraint.target;
                names[root].Add(constraint.name);
                if (!dimLabels.ContainsKey(constraint.dim))
                {
                    string label = constraint.name == null ? null : constraint.name.Split(' ')[0];
                    dimLabels.Add(constraint.dim, string.IsNullOrEmpty(label) ? "dimension " + constraint.dim : label);
                }
            }

            const int maxBlocksShown = 5;
            const int maxNamesShown = 10;
            StringBuilder sb = new StringBuilder();
            int bad = 0;
            foreach (int root in roots)
            {
                double min = double.PositiveInfinity;
                double max = double.NegativeInfinity;
                foreach (int d in dimLabels.Keys)
                {
                    sums[root].TryGetValue(d, out double s); //0 if the block has no sum constraints in this dimension
                    min = Math.Min(min, s);
                    max = Math.Max(max, s);
                }
                List<string> nm = names[root];
                if (max - min <= tol * nm.Count) continue;
                bad++;
                if (bad > maxBlocksShown) continue;
                List<string> parts = new List<string>();
                foreach (int d in dimLabels.Keys)
                {
                    sums[root].TryGetValue(d, out double s);
                    parts.Add(dimLabels[d] + " targets sum to " + s.ToString("G8"));
                }
                sb.Append(" Block with " + string.Join(", ", nm.Take(maxNamesShown)) + (nm.Count > maxNamesShown ? ", ... (" + nm.Count + " in all)" : "") + ": " + string.Join(", ", parts) + ".");
            }
            if (bad == 0) return null;
            return "the rows/cols fall into " + roots.Count + " independent block" + G.S(roots.Count) + " (linked through non-zero cells), and in " + bad + " of them the row and col targets do not add up to the same, so there is no solution." + sb.ToString() + (bad > maxBlocksShown ? " (Only the first " + maxBlocksShown + " are shown.)" : "");
        }

        /// <summary>
        /// One GRAS step for one constraint (cells are scaled in place). Returns the gap (sum - target) before the step.
        /// Sets info.status (Ok if the step went well), and updates the Newton statistics in info if Newton is used.
        /// status = Infeasible if the constraint has no terms with the same sign as the target: since signs never change
        /// and zeros stay zero, such a constraint can never be met. status = Diverged if the sum is infinite or NaN (overflow).
        /// The step is done in the orientation where the target is >= 0 ('same' = terms with the target's sign). So if the signs
        /// of all cells and targets are flipped, exactly the same numbers are computed, and the result is exactly the same with
        /// signs flipped. (This only relies on rounding being symmetric around 0, which it is in IEEE double arithmetic.)
        /// </summary>
        private static double GRASScaleConstraint(double[] x, OptimizeConstraint constraint, double[] w, OptimizeGRASOptions options, OptimizeGRASInfo info)
        {
            double tol = options.tol;
            double positiveSum = 0d; //sum of positive terms (coefficient * cell)
            double negativeSum = 0d; //sum of abs(negative terms)
            for (int n = 0; n < constraint.cells.Count; n++)
            {
                double term = constraint.coefficients[n] * x[constraint.cells[n]];
                if (term > 0d) positiveSum += term;
                else negativeSum -= term;
            }
            double gap = positiveSum - negativeSum - constraint.target;
            info.status = EGrasStatus.Ok;
            if (G.IsNumericalError(gap))
            {
                info.status = EGrasStatus.Diverged; //some cells have overflowed
                return gap;
            }
            if ((positiveSum == 0d && constraint.target > tol) || (negativeSum == 0d && constraint.target < -tol))
            {
                info.status = EGrasStatus.Infeasible;
                return gap;
            }
            if (positiveSum + negativeSum == 0d) return gap; //nothing to scale

            //Orientation: flip if target < 0. For target = 0, flip if positiveSum < negativeSum (if they are equal, f = 1 anyway).
            bool flip = constraint.target < 0d || (constraint.target == 0d && positiveSum < negativeSum);
            double same = flip ? negativeSum : positiveSum; //sum of abs(terms) with the same sign as the target
            double opposite = flip ? positiveSum : negativeSum; //sum of abs(terms) with the opposite sign
            double f = GRASFactor(same, opposite, Math.Abs(constraint.target));

            if (f > 0d && !G.IsNumericalError(f) && OptimizePreciseEntropy.GRASPreciseNeeded(constraint, w))
            {
                //The cells' sizes (|coefficient| / weight) are not all the same, so the closed-form factor f is not the exact
                //step. For row/col sums without weights this is never the case (all sizes are 1), so the closed form below
                //is used. (f = 0 or f = infinity just sets cells to 0, which is the same whatever the coefficients and weights.)
                OptimizePreciseEntropy.GRASPreciseStep(x, constraint, w, flip, Math.Abs(constraint.target), f, options, info);
                return gap;
            }

            for (int n = 0; n < constraint.cells.Count; n++)
            {
                int k = constraint.cells[n];
                double term = constraint.coefficients[n] * x[k];
                if (flip) term = -term;
                if (term > 0d) x[k] *= f; //same sign as the target
                else if (term < 0d) x[k] /= f; //opposite sign. Zeros are not touched
            }
            return gap;
        }

        /// <summary>
        /// The factor f > 0 so that f * same - opposite / f = target, for target >= 0 (positive root of a second order equation).
        /// 'same' is the sum of abs(terms) with the same sign as the target, 'opposite' the sum of abs(terms) with the opposite sign.
        /// With target >= 0 the formula does not lose precision by cancellation, and it is written with the ratios target / same
        /// and opposite / same, so that very small or very large cell values do not underflow or overflow.
        /// f = 0 sets the same-sign terms to 0 (only such terms and target = 0), f = infinity sets the opposite terms to 0
        /// (no same-sign terms and target close to 0). Infeasible constraints are caught before this is called.
        /// </summary>
        private static double GRASFactor(double same, double opposite, double target)
        {
            if (target == 0d && same == opposite) return 1d; //exactly 1 (so that the two orientations give the same result)
            if (same > 0d)
            {
                double t = target / same;
                double o = opposite / same;
                return (t + Math.Sqrt(t * t + 4d * o)) / 2d; //same root as (target + sqrt(target^2 + 4 * same * opposite)) / (2 * same)
            }
            if (opposite > 0d) return double.PositiveInfinity;
            return 1d; //no non-zero terms: nothing to scale
        }

        /// <summary>
        /// Sum of coefficient * cell for a constraint.
        /// </summary>
        private static double GRASSum(double[] x, OptimizeConstraint constraint)
        {
            double sum = 0d;
            for (int n = 0; n < constraint.cells.Count; n++) sum += constraint.coefficients[n] * x[constraint.cells[n]];
            return sum;
        }

        /// <summary>
        /// Largest abs gap (sum - target) over the constraints, for the cells x + fixedPart (fixedPart may be null).
        /// largest: the constraint with that gap.
        /// </summary>
        private static double GRASMaxGap(double[] x, double[] fixedPart, List<OptimizeConstraint> constraints, out int largest)
        {
            double max = 0d;
            largest = 0;
            for (int c = 0; c < constraints.Count; c++)
            {
                OptimizeConstraint constraint = constraints[c];
                double sum = 0d;
                for (int n = 0; n < constraint.cells.Count; n++)
                {
                    int k = constraint.cells[n];
                    double v = fixedPart == null ? x[k] : x[k] + fixedPart[k]; //the same as after adding the fixed parts back
                    sum += constraint.coefficients[n] * v;
                }
                double gap = Math.Abs(sum - constraint.target);
                if (gap > max || G.IsNumericalError(gap))
                {
                    max = gap;
                    largest = c;
                    if (G.IsNumericalError(gap)) break; //NaN or infinite: that is the answer
                }
            }
            return max;
        }

        public static double Theta(double x)
        {
            return x * Math.Log(x) - x + 1;
        }

        public static double Thetadiff(double x)
        {
            return Math.Log(x);
        }


        private static double RasErrors(double[,] x, double[] r2, double[] c2, int ni, int nj)
        {
            // ---- Convergence test ----
            double max = 0;

            // Note: For checking error, we must mentally "add back" the fixed cells
            // which is equivalent to checking active sum against adjR/adjC
            for (int i = 0; i < ni; i++)
            {
                double sum = 0;
                for (int j = 0; j < nj; j++) sum += x[i, j];
                max = Math.Max(max, Math.Abs(sum - r2[i]));
            }

            for (int j = 0; j < nj; j++)
            {
                double sum = 0;
                for (int i = 0; i < ni; i++) sum += x[i, j];
                max = Math.Max(max, Math.Abs(sum - c2[j]));
            }

            return max;
        }

        private static void RasScaleCols(double[,] x, double[] c2, int ni, int nj)
        {
            // ---- Column scaling ----
            for (int j = 0; j < nj; j++)
            {
                double sum = 0;
                for (int i = 0; i < ni; i++) sum += x[i, j];

                if (sum != 0d) //Avoid division by zero if all cells in col are fixed/zero. Note: sum may be < 0 if all cells are <= 0
                {
                    double factor = c2[j] / sum;
                    //if (factor < 0d) new Error("RAS: col #" + (j + 1) + " has target " + c2[j].ToString("G8") + " (after subtracting any #exo cells), but its cells sum to " + sum.ToString("G8") + ", with the opposite sign. RAS cannot change the sign of cells.");
                    for (int i = 0; i < ni; i++) x[i, j] *= factor;
                }
            }
        }

        private static void RasScaleRows(double[,] x, double[] r2, int ni, int nj)
        {
            // ---- Row scaling ----
            for (int i = 0; i < ni; i++)
            {
                double sum = 0;
                for (int j = 0; j < nj; j++) sum += x[i, j];

                if (sum != 0d) //Avoid division by zero if all cells in row are fixed/zero. Note: sum may be < 0 if all cells are <= 0
                {
                    double factor = r2[i] / sum;
                    //if (factor < 0d) new Error("RAS: row #" + (i + 1) + " has target " + r2[i].ToString("G8") + " (after subtracting any #exo cells), but its cells sum to " + sum.ToString("G8") + ", with the opposite sign. RAS cannot change the sign of cells.");
                    for (int j = 0; j < nj; j++) x[i, j] *= factor;
                }
            }
        }


        /// <summary>
        /// Removes inside x (setting to 0) and restores exogenized cells, while adjusting row and col sums
        /// </summary>
        private static void ExoRemove(bool remove, double[,] x, double[] adjR, double[] adjC, double[,] exo, int ni, int nj)
        {
            if (exo != null)
            {
                if (remove)
                {
                    for (int i = 0; i < ni; i++)
                    {
                        for (int j = 0; j < nj; j++)
                        {
                            if (!G.IsNumericalError(exo[i, j]))
                            {
                                adjR[i] -= exo[i, j];
                                adjC[j] -= exo[i, j];
                                x[i, j] -= exo[i, j]; // Temporarily 0, if factor is 1
                            }
                        }
                    }
                }
                else
                {
                    // Restore fixed cells
                    for (int i = 0; i < ni; i++)
                    {
                        for (int j = 0; j < nj; j++)
                        {
                            if (!G.IsNumericalError(exo[i, j]))
                            {
                                x[i, j] += exo[i, j];
                            }
                        }
                    }
                }
            }
        }

        private static double[,] Bounds2Exo(double[] boundsLower, double[] boundsUpper, double[] boundsFactor, int ni, int nj)
        {
            double[,] exo = null;

            if (boundsLower != null && boundsUpper != null && boundsFactor != null)
            {
                exo = new double[ni, nj];
                if (boundsLower.Length != boundsUpper.Length) new Error("Bounds upper/lower sizes do not match");
                if (boundsLower.Length != boundsFactor.Length) new Error("Bounds upper/lower/factor sizes do not match");
                for (int k = 0; k < boundsLower.Length; k++)
                {
                    int i = k / nj;
                    int j = k % nj;
                    exo[i, j] = double.NaN;
                    if (G.IsNumericalError(boundsLower[k]) || G.IsNumericalError(boundsUpper[k]))
                    {
                        //do nothing
                    }
                    else
                    {
                        double factor = boundsFactor[k]; //1d per default                        
                        if (G.IsNumericalError(factor)) new Error("Bounds factor with missing value");
                        if (boundsLower[k] == boundsUpper[k])
                        {
                            exo[i, j] = factor * boundsLower[k];
                        }
                        else new Error("Bounds upper/lower are different");
                    }
                }
            }

            return exo;
        }
    }

    /// <summary>
    /// TTH: For GRAS, this introduces a solver for the rows/cols in case we have constraints that are dissimilar in absolute size
    /// (or cells with different weights).
    /// It involves a Newton step, which is ok in itself, but the whole thing ought to be tested well before unleashed.
    /// In normal cases like c11*f + c12*f - c13/f = tot, the f's solve as a quadratic. When the constraints are not simple additive
    /// like here, exponents of f must be used to be 100% correct, like ...*f^(0.342). That is what the solver handles.
    /// </summary>
    public static class OptimizePreciseEntropy
    {        
        // For one constraint sum(coefficient * cell) = target, the exact minimum entropy step scales each cell by
        // exp(+size * lambda) if its term (coefficient * cell) has the same sign as the target, and by exp(-size * lambda) if
        // it has the opposite sign, where size = |coefficient| / weight (see GRASSize()). When all sizes in a constraint are the
        // same, this is the closed-form GRAS factor, so these methods are only used for constraints with different sizes.
        // Like GRASScaleConstraint(), everything is done in the orientation where the target is >= 0, so flipping the sign
        // of all cells and targets still gives exactly the same result with signs flipped.
        // These methods are only called for constraints whose sizes differ, so plain row/col sums without weights never get here.

        /// <summary>
        /// The size (exponent) of a cell in a constraint: |coefficient| / weight. Without weights (w = null) the weight is 1.
        /// </summary>
        public static double GRASSize(OptimizeConstraint constraint, int n, double[] w)
        {
            double size = Math.Abs(constraint.coefficients[n]);
            if (w != null) size /= w[constraint.cells[n]];
            return size;
        }

        /// <summary>
        /// True if the cells of the constraint do not all have the same size (see GRASSize()), so that the closed-form factor
        /// is not the exact step. Always false for row/col sums without weights.
        /// </summary>
        public static bool GRASPreciseNeeded(OptimizeConstraint constraint, double[] w)
        {
            if (w == null && constraint.dim >= 0) return false; //sum constraint without weights: all sizes are 1 (shortcut)
            if (constraint.cells.Count < 2) return false;
            double size0 = GRASSize(constraint, 0, w);
            for (int n = 1; n < constraint.cells.Count; n++)
            {
                if (GRASSize(constraint, n, w) != size0) return true;
            }
            return false;
        }

        /// <summary>
        /// Exact minimum entropy step for one constraint whose cells have different sizes (cells are scaled in place).
        /// lambda is found by a safeguarded Newton method, so that |sum - target| &lt; options.tol. target is abs(target), and flip
        /// tells whether the terms must be sign-flipped to match that orientation (as in GRASScaleConstraint()).
        /// f is the closed-form GRAS factor (0 &lt; f &lt; infinity), used for the starting guess.
        /// The number of Newton steps is added to the statistics in info.
        /// </summary>
        public static void GRASPreciseStep(double[] x, OptimizeConstraint constraint, double[] w, bool flip, double target, double f, OptimizeGRASOptions options, OptimizeGRASInfo info)
        {
            double tol = options.tol;
            //TTH: This actually seems robust. Analytical derivatives are used, there are bounds, bisection may be used.
            const int maxNewtonIterations = 100;
            //Starting guess: lambda as if all cells had their average size (weighted by abs(term)), so that the
            //cells move as with the closed-form factor f
            double absSum = 0d; //sum of abs(terms)
            double sizeSum = 0d; //sum of abs(terms) * sizes
            double maxSize = 0d; //largest size with a non-zero term
            for (int n = 0; n < constraint.cells.Count; n++)
            {
                double term = Math.Abs(constraint.coefficients[n] * x[constraint.cells[n]]);
                if (term == 0d) continue;
                double size = GRASSize(constraint, n, w);
                absSum += term;
                sizeSum += term * size;
                maxSize = Math.Max(maxSize, size);
            }
            double lambda = Math.Log(f) * absSum / sizeSum;
            double maxStep = 1d / maxSize; //so that no cell changes by more than a factor e in one Newton step

            //Safeguarded Newton: the sum increases with lambda, so [lo, hi] always brackets the solution. If a Newton step
            //would leave the bracket, we bisect instead.
            double lo = double.NegativeInfinity;
            double hi = double.PositiveInfinity;
            int steps = 0; //Newton steps taken (bisection steps included)
            bool solved = false;
            for (int i = 0; i < maxNewtonIterations; i++)
            {
                double sum; double derivative;
                GRASPreciseSum(x, constraint, w, flip, lambda, out sum, out derivative);
                double h = sum - target;
                if (double.IsNaN(h)) break; //the cells are NaN already: give up here (the outer loop reports it as diverged)
                if (Math.Abs(h) < tol)
                {
                    solved = true; //solved within the global tolerance
                    break;
                }
                if (h < 0d) lo = lambda;
                else hi = lambda;
                double step = -h / derivative;
                if (double.IsNaN(step)) step = h > 0d ? -maxStep : maxStep; //the sum overflowed (h and derivative infinite): step back
                if (step > maxStep) step = maxStep;
                if (step < -maxStep) step = -maxStep;
                double next = lambda + step;
                if (!(next > lo && next < hi)) next = 0.5d * (lo + hi);
                lambda = next;
                steps++;
            }

            //Statistics. Not solving within tol is not an error in itself: the outer GRAS loop just takes another pass.
            info.newtonSolves++;
            info.newtonSteps += steps;
            info.newtonMaxSteps = Math.Max(info.newtonMaxSteps, steps);
            if (!solved) info.newtonUnsolved++;

            for (int n = 0; n < constraint.cells.Count; n++)
            {
                int k = constraint.cells[n];
                double term = constraint.coefficients[n] * x[k];
                if (flip) term = -term;
                double size = GRASSize(constraint, n, w);
                if (term > 0d) x[k] *= Math.Exp(size * lambda); //same sign as the target
                else if (term < 0d) x[k] *= Math.Exp(-size * lambda); //opposite sign. Zeros are not touched
            }
        }

        /// <summary>
        /// The sum of the (orientation-flipped) terms if the cells were scaled with lambda as in GRASPreciseStep(), and its
        /// derivative with respect to lambda (always > 0).
        /// </summary>
        private static void GRASPreciseSum(double[] x, OptimizeConstraint constraint, double[] w, bool flip, double lambda, out double sum, out double derivative)
        {
            sum = 0d;
            derivative = 0d;
            for (int n = 0; n < constraint.cells.Count; n++)
            {
                double term = constraint.coefficients[n] * x[constraint.cells[n]];
                if (flip) term = -term;
                double size = GRASSize(constraint, n, w);
                if (term > 0d)
                {
                    double e = term * Math.Exp(size * lambda);
                    sum += e;
                    derivative += size * e;
                }
                else if (term < 0d)
                {
                    double e = term * Math.Exp(-size * lambda); //e < 0
                    sum += e;
                    derivative -= size * e;
                }
            }
        }
    }
}

