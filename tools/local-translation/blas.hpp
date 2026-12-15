#pragma once
// Minimal BLAS subset used by the local translator (Accelerate / OpenBLAS stand-in).
#include <cmath>

enum { CblasRowMajor = 101, CblasNoTrans = 111, CblasTrans = 112 };

inline float cblas_sdot(int n, const float *x, int incx, const float *y, int incy) {
    float sum = 0.f;
    for (int i = 0; i < n; ++i) sum += x[i * incx] * y[i * incy];
    return sum;
}

inline void cblas_sscal(int n, float a, float *x, int incx) {
    for (int i = 0; i < n; ++i) x[i * incx] *= a;
}

inline void cblas_saxpy(int n, float a, const float *x, int incx, float *y, int incy) {
    for (int i = 0; i < n; ++i) y[i * incy] += a * x[i * incx];
}

inline void cblas_sgemv(int /*order*/, int trans, int m, int n, float alpha, const float *a, int lda,
                        const float *x, int incx, float beta, float *y, int incy) {
    if (trans == CblasTrans) {
        for (int j = 0; j < n; ++j) {
            float sum = 0.f;
            for (int i = 0; i < m; ++i) sum += a[i * lda + j] * x[i * incx];
            y[j * incy] = alpha * sum + beta * y[j * incy];
        }
    } else {
        for (int i = 0; i < m; ++i) {
            float sum = 0.f;
            const float *row = a + i * lda;
            for (int j = 0; j < n; ++j) sum += row[j] * x[j * incx];
            y[i * incy] = alpha * sum + beta * y[i * incy];
        }
    }
}

// Used as: CblasRowMajor, CblasNoTrans, CblasTrans → C = A * B^T
inline void cblas_sgemm(int /*order*/, int /*transa*/, int /*transb*/, int rows, int count, int k,
                        float alpha, const float *a, int lda, const float *b, int ldb,
                        float beta, float *c, int ldc) {
    for (int i = 0; i < rows; ++i) {
        for (int j = 0; j < count; ++j) {
            float sum = 0.f;
            for (int t = 0; t < k; ++t) sum += a[i * lda + t] * b[j * ldb + t];
            c[i * ldc + j] = alpha * sum + beta * c[i * ldc + j];
        }
    }
}
