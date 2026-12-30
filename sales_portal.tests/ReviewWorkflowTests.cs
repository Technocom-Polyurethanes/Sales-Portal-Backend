using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.Services;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using sales_portal.infrastructure;
using sales_portal.infrastructure.Contexts;
using Xunit;

namespace SalesPortal.Tests;

[Collection(ProcessEnvironment.Name)]
public class ReviewWorkflowTests : IClassFixture<SalesPortalApiFactory>
{
    private readonly SalesPortalApiFactory _factory;

    public ReviewWorkflowTests(SalesPortalApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Submit_withdraw_request_changes_resubmit_approve_and_revoke_transitions_work()
    {
        using var db = new TestDatabase();
        var setup = SeedReviewUsers(db);
        var offerService = TestFactory.CreateOfferService(db.Context);
        var reviewService = TestFactory.CreateReviewService(db.Context);

        var created = await offerService.CreateAsync(BuildDraft(setup), setup.Sales.Id, CancellationToken.None);
        Assert.Equal(ReviewStatus.NotSubmitted, created.ReviewStatus);
        Assert.Equal(1, created.ContentRevision);

        var submitted = await reviewService.SubmitOfferAsync(created.Id, created.ContentRevision, setup.Sales.Id, CancellationToken.None);
        Assert.Equal(ReviewStatus.PendingReview, submitted.ReviewStatus);
        Assert.Equal(setup.Sales.FullName, submitted.SubmittedByName);

        var withdrawn = await reviewService.WithdrawOfferAsync(created.Id, submitted.ContentRevision, setup.Sales.Id, CancellationToken.None);
        Assert.Equal(ReviewStatus.NotSubmitted, withdrawn.ReviewStatus);

        submitted = await reviewService.SubmitOfferAsync(created.Id, withdrawn.ContentRevision, setup.Sales.Id, CancellationToken.None);
        await Assert.ThrowsAsync<ValidationException>(() =>
            reviewService.ReviewOfferAsync(
                created.Id,
                new ReviewDecisionRequestDto { Decision = ReviewDecision.RequestChanges, Note = "  ", ContentRevision = submitted.ContentRevision },
                setup.Reviewer.Id,
                CancellationToken.None));

        var changes = await reviewService.ReviewOfferAsync(
            created.Id,
            new ReviewDecisionRequestDto { Decision = ReviewDecision.RequestChanges, Note = "Fix unit price", ContentRevision = submitted.ContentRevision },
            setup.Reviewer.Id,
            CancellationToken.None);
        Assert.Equal(ReviewStatus.ChangesRequested, changes.ReviewStatus);
        Assert.Equal("Fix unit price", changes.ReviewNotes);
        Assert.Equal(setup.Reviewer.FullName, changes.ReviewedByName);

        submitted = await reviewService.SubmitOfferAsync(created.Id, changes.ContentRevision, setup.Sales.Id, CancellationToken.None);
        var approved = await reviewService.ReviewOfferAsync(
            created.Id,
            new ReviewDecisionRequestDto { Decision = ReviewDecision.Approve, ContentRevision = submitted.ContentRevision },
            setup.Reviewer.Id,
            CancellationToken.None);
        Assert.Equal(ReviewStatus.Approved, approved.ReviewStatus);
        Assert.Null(approved.ReviewNotes);

        var revoked = await reviewService.ReviewOfferAsync(
            created.Id,
            new ReviewDecisionRequestDto { Decision = ReviewDecision.Revoke, Note = "Wrong discount", ContentRevision = approved.ContentRevision },
            setup.Reviewer.Id,
            CancellationToken.None);
        Assert.Equal(ReviewStatus.ChangesRequested, revoked.ReviewStatus);

        var history = await reviewService.GetOfferReviewsAsync(created.Id, CancellationToken.None);
        Assert.Equal(["revoked", "approved", "submitted", "changes_requested", "submitted", "withdrawn", "submitted"],
            history.Select(h => h.Action));
    }

    [Fact]
    public async Task Incomplete_draft_cannot_be_submitted_for_review()
    {
        using var db = new TestDatabase();
        var setup = SeedReviewUsers(db);
        var offerService = TestFactory.CreateOfferService(db.Context);
        var reviewService = TestFactory.CreateReviewService(db.Context);

        var emptyDraft = BuildDraft(setup);
        emptyDraft.Lines.Clear();
        var created = await offerService.CreateAsync(emptyDraft, setup.Sales.Id, CancellationToken.None);

        await Assert.ThrowsAsync<OfferValidationException>(() =>
            reviewService.SubmitOfferAsync(created.Id, created.ContentRevision, setup.Sales.Id, CancellationToken.None));
    }

    [Fact]
    public async Task Stale_content_revision_is_rejected_and_edits_invalidate_approval_but_keep_changes_requested()
    {
        using var db = new TestDatabase();
        var setup = SeedReviewUsers(db);
        var offerService = TestFactory.CreateOfferService(db.Context);
        var reviewService = TestFactory.CreateReviewService(db.Context);

        var created = await offerService.CreateAsync(BuildDraft(setup), setup.Sales.Id, CancellationToken.None);
        var submitted = await reviewService.SubmitOfferAsync(created.Id, created.ContentRevision, setup.Sales.Id, CancellationToken.None);

        var updated = await offerService.UpdateAsync(created.Id, BuildDraft(setup, rate: 120m), setup.Sales.Id, CancellationToken.None);
        Assert.Equal(ReviewStatus.NotSubmitted, updated.ReviewStatus);
        Assert.Equal(2, updated.ContentRevision);

        var staleError = await Assert.ThrowsAsync<ConflictException>(() =>
            reviewService.ReviewOfferAsync(
                created.Id,
                new ReviewDecisionRequestDto { Decision = ReviewDecision.Approve, ContentRevision = 1 },
                setup.Reviewer.Id,
                CancellationToken.None));
        Assert.Equal("review.stale", staleError.Code);

        submitted = await reviewService.SubmitOfferAsync(created.Id, updated.ContentRevision, setup.Sales.Id, CancellationToken.None);
        await reviewService.ReviewOfferAsync(
            created.Id,
            new ReviewDecisionRequestDto { Decision = ReviewDecision.Approve, ContentRevision = submitted.ContentRevision },
            setup.Reviewer.Id,
            CancellationToken.None);

        var afterApprovalEdit = await offerService.UpdateAsync(created.Id, BuildDraft(setup, rate: 130m), setup.Sales.Id, CancellationToken.None);
        Assert.Equal(ReviewStatus.NotSubmitted, afterApprovalEdit.ReviewStatus);
        Assert.Equal(3, afterApprovalEdit.ContentRevision);

        submitted = await reviewService.SubmitOfferAsync(created.Id, afterApprovalEdit.ContentRevision, setup.Sales.Id, CancellationToken.None);
        var changes = await reviewService.ReviewOfferAsync(
            created.Id,
            new ReviewDecisionRequestDto { Decision = ReviewDecision.RequestChanges, Note = "Adjust rate", ContentRevision = submitted.ContentRevision },
            setup.Reviewer.Id,
            CancellationToken.None);

        var afterChangesEdit = await offerService.UpdateAsync(created.Id, BuildDraft(setup, rate: 125m), setup.Sales.Id, CancellationToken.None);
        Assert.Equal(ReviewStatus.ChangesRequested, afterChangesEdit.ReviewStatus);
        Assert.Equal("Adjust rate", afterChangesEdit.ReviewNotes);
        Assert.Equal(4, afterChangesEdit.ContentRevision);
    }

    [Fact]
    public async Task Reviewer_cannot_self_review_and_cannot_revoke_after_issue()
    {
        using var db = new TestDatabase();
        var setup = SeedReviewUsers(db);
        var offerService = TestFactory.CreateOfferService(db.Context);
        var reviewService = TestFactory.CreateReviewService(db.Context);

        var selfCreated = await offerService.CreateAsync(BuildDraft(setup), setup.Reviewer.Id, CancellationToken.None);
        var submittedSelf = await reviewService.SubmitOfferAsync(selfCreated.Id, selfCreated.ContentRevision, setup.Sales.Id, CancellationToken.None);

        var selfError = await Assert.ThrowsAsync<ForbiddenException>(() =>
            reviewService.ReviewOfferAsync(
                selfCreated.Id,
                new ReviewDecisionRequestDto { Decision = ReviewDecision.Approve, ContentRevision = submittedSelf.ContentRevision },
                setup.Reviewer.Id,
                CancellationToken.None));
        Assert.Equal("review.self_review", selfError.Code);

        var salesCreated = await offerService.CreateAsync(BuildDraft(setup), setup.Sales.Id, CancellationToken.None);
        var submittedSales = await reviewService.SubmitOfferAsync(salesCreated.Id, salesCreated.ContentRevision, setup.Sales.Id, CancellationToken.None);
        var approved = await reviewService.ReviewOfferAsync(
            salesCreated.Id,
            new ReviewDecisionRequestDto { Decision = ReviewDecision.Approve, ContentRevision = submittedSales.ContentRevision },
            setup.Reviewer.Id,
            CancellationToken.None);

        await offerService.UpdateStatusAsync(salesCreated.Id, new UpdateOfferStatusDto { Status = OfferStatus.Issued }, setup.Sales.Id, CancellationToken.None);

        var revokeError = await Assert.ThrowsAsync<ConflictException>(() =>
            reviewService.ReviewOfferAsync(
                salesCreated.Id,
                new ReviewDecisionRequestDto { Decision = ReviewDecision.Revoke, Note = "Too late", ContentRevision = approved.ContentRevision },
                setup.Reviewer.Id,
                CancellationToken.None));
        Assert.Equal("review.already_issued", revokeError.Code);
    }

    [Fact]
    public async Task Issue_gate_and_print_gate_enforce_approval_across_roles_and_versions()
    {
        using var db = new TestDatabase();
        var setup = SeedReviewUsers(db);
        var offerService = TestFactory.CreateOfferService(db.Context);
        var reviewService = TestFactory.CreateReviewService(db.Context);

        var v1 = await offerService.CreateAsync(BuildDraft(setup), setup.Sales.Id, CancellationToken.None);

        var issueErr = await Assert.ThrowsAsync<ConflictException>(() =>
            offerService.UpdateStatusAsync(v1.Id, new UpdateOfferStatusDto { Status = OfferStatus.Issued }, setup.Sales.Id, CancellationToken.None));
        Assert.Equal("review.required", issueErr.Code);

        // Unapproved: Admin can print, non-Admin cannot.
        Assert.True((await offerService.GetByIdAsync(v1.Id, CancellationToken.None, setup.Admin.Id))!.CanPrint);
        Assert.False((await offerService.GetByIdAsync(v1.Id, CancellationToken.None, setup.Sales.Id))!.CanPrint);
        Assert.False((await offerService.GetByIdAsync(v1.Id, CancellationToken.None, setup.Accountant.Id))!.CanPrint);
        Assert.False((await offerService.GetByIdAsync(v1.Id, CancellationToken.None, setup.Reviewer.Id))!.CanPrint);

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            reviewService.AuthorizeOfferPrintAsync(v1.Id, new PrintOfferRequestDto(), setup.Sales.Id, CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            offerService.GetDocumentAsync(v1.Id, CancellationToken.None, setup.Sales.Id));
        Assert.NotNull(await offerService.GetDocumentAsync(v1.Id, CancellationToken.None, setup.Admin.Id));

        // Approve and issue v1, then revise to v2.
        var submitted = await reviewService.SubmitOfferAsync(v1.Id, v1.ContentRevision, setup.Sales.Id, CancellationToken.None);
        await reviewService.ReviewOfferAsync(
            v1.Id,
            new ReviewDecisionRequestDto { Decision = ReviewDecision.Approve, ContentRevision = submitted.ContentRevision },
            setup.Reviewer.Id,
            CancellationToken.None);
        await offerService.UpdateStatusAsync(v1.Id, new UpdateOfferStatusDto { Status = OfferStatus.Issued }, setup.Sales.Id, CancellationToken.None);

        var v2 = await offerService.ReviseAsync(v1.Id, setup.Sales.Id, CancellationToken.None);
        Assert.Equal(ReviewStatus.NotSubmitted, v2.ReviewStatus);
        Assert.False((await offerService.GetByIdAsync(v2.Id, CancellationToken.None, setup.Sales.Id))!.CanPrint);
        // Superseded approved v1 remains printable by everyone.
        Assert.True((await offerService.GetByIdAsync(v1.Id, CancellationToken.None, setup.Sales.Id))!.CanPrint);
        Assert.NotNull(await offerService.GetDocumentAsync(v1.Id, CancellationToken.None, setup.Sales.Id));

        // Non-latest v1 cannot be submitted again.
        await Assert.ThrowsAsync<ConflictException>(() =>
            reviewService.SubmitOfferAsync(v1.Id, v1.ContentRevision, setup.Sales.Id, CancellationToken.None));
    }

    [Fact]
    public async Task Deleting_an_offer_chain_removes_its_review_history()
    {
        using var db = new TestDatabase();
        var setup = SeedReviewUsers(db);
        var offerService = TestFactory.CreateOfferService(db.Context);
        var reviewService = TestFactory.CreateReviewService(db.Context);

        var created = await offerService.CreateAsync(BuildDraft(setup), setup.Sales.Id, CancellationToken.None);
        await reviewService.SubmitOfferAsync(created.Id, created.ContentRevision, setup.Sales.Id, CancellationToken.None);
        Assert.Single(db.Context.DocumentReviews);

        Assert.True(await offerService.DeleteAsync(created.Id, CancellationToken.None));
        Assert.Empty(db.Context.DocumentReviews);
    }

    [Fact]
    public async Task Http_review_queue_summary_print_and_issue_endpoints_respect_roles_and_gates()
    {
        var seed = await SeedHttpAsync();
        using var salesA = _factory.CreateAuthenticatedClient(seed.SalesA, "Sales");
        using var salesB = _factory.CreateAuthenticatedClient(seed.SalesB, "Sales");
        using var reviewer = _factory.CreateAuthenticatedClient(seed.Reviewer, "Reviewer");
        using var accountant = _factory.CreateAuthenticatedClient(seed.Accountant, "Accountant");
        using var admin = _factory.CreateAuthenticatedClient(seed.Admin, "Admin");

        var offerA = await CreateOfferAsync(salesA, seed);
        var offerB = await CreateOfferAsync(salesB, seed);
        var offerAId = offerA.GetProperty("id").GetGuid();
        var offerBId = offerB.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await salesA.PostAsJsonAsync($"/api/offers/{offerAId}/submit-review", new { contentRevision = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await salesB.PostAsJsonAsync($"/api/offers/{offerBId}/submit-review", new { contentRevision = 1 })).StatusCode);

        // Print blocked before approval for Sales/Accountant/Reviewer, allowed for Admin.
        var printSales = await salesA.PostAsJsonAsync($"/api/offers/{offerAId}/print", new { });
        Assert.Equal(HttpStatusCode.Forbidden, printSales.StatusCode);
        Assert.Equal("review.required", (await ReadJsonAsync(printSales)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.GetAsync($"/api/offers/{offerAId}/document")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/offers/{offerAId}/print", new { })).StatusCode);

        // Issue blocked with 409 review.required before approval.
        var issueUnapproved = await salesA.PatchAsJsonAsync($"/api/offers/{offerAId}/status", new { status = "Issued" });
        Assert.Equal(HttpStatusCode.Conflict, issueUnapproved.StatusCode);
        Assert.Equal("review.required", (await ReadJsonAsync(issueUnapproved)).GetProperty("code").GetString());

        // Queue scoping: Reviewer sees both; SalesA sees only offerA; Accountant gets 403.
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.GetAsync("/api/reviews/queue")).StatusCode);
        var reviewerQueue = await ReadJsonAsync(await reviewer.GetAsync("/api/reviews/queue"));
        Assert.Contains(reviewerQueue.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == offerAId);
        Assert.Contains(reviewerQueue.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == offerBId);

        var salesAQueue = await ReadJsonAsync(await salesA.GetAsync("/api/reviews/queue"));
        Assert.Contains(salesAQueue.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == offerAId);
        Assert.DoesNotContain(salesAQueue.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == offerBId);

        // Reviewer approves offerA; SalesA can now print and issue it.
        var approveResp = await reviewer.PostAsJsonAsync(
            $"/api/offers/{offerAId}/review",
            new { decision = "Approve", contentRevision = 1 });
        Assert.Equal(HttpStatusCode.OK, approveResp.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await salesA.PostAsJsonAsync($"/api/offers/{offerAId}/print", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await salesA.GetAsync($"/api/offers/{offerAId}/document")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await salesA.PatchAsJsonAsync($"/api/offers/{offerAId}/status", new { status = "Issued" })).StatusCode);

        var summary = await ReadJsonAsync(await reviewer.GetAsync("/api/reviews/summary"));
        Assert.True(summary.GetProperty("approvedThisMonth").GetInt32() >= 1);
    }

    [Fact]
    public async Task Admin_release_unlocks_sales_print_and_content_edit_relocks_it()
    {
        var seed = await SeedHttpAsync();
        using var sales = _factory.CreateAuthenticatedClient(seed.SalesA, "Sales");
        using var admin = _factory.CreateAuthenticatedClient(seed.Admin, "Admin");

        var created = await CreateOfferAsync(sales, seed);
        var id = created.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync($"/api/offers/{id}/print", new { })).StatusCode);

        var releaseResp = await admin.PostAsJsonAsync($"/api/offers/{id}/release", new { reason = "Urgent tender" });
        Assert.Equal(HttpStatusCode.OK, releaseResp.StatusCode);
        var releasedOffer = await ReadJsonAsync(releaseResp);
        Assert.True(releasedOffer.GetProperty("isReleased").GetBoolean());
        Assert.True(releasedOffer.GetProperty("issuedWithoutApproval").GetBoolean());

        // Sales can now print, and the released offer stays visible in the review queue.
        Assert.Equal(HttpStatusCode.OK, (await sales.PostAsJsonAsync($"/api/offers/{id}/print", new { })).StatusCode);
        var queue = await ReadJsonAsync(await admin.GetAsync("/api/reviews/queue"));
        Assert.Contains(queue.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == id);

        // Editing content clears the release and locks Sales printing again.
        var updateResp = await sales.PutAsJsonAsync($"/api/offers/{id}", BuildOfferPayload(seed, rate: 150m));
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var updatedOffer = await ReadJsonAsync(updateResp);
        Assert.False(updatedOffer.GetProperty("isReleased").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync($"/api/offers/{id}/print", new { })).StatusCode);
    }

    [Fact]
    public async Task Admin_can_override_every_workflow_lock_and_non_admins_receive_403_with_audit_logged()
    {
        var seed = await SeedHttpAsync();
        using var sales = _factory.CreateAuthenticatedClient(seed.SalesA, "Sales");
        using var reviewer = _factory.CreateAuthenticatedClient(seed.Reviewer, "Reviewer");
        using var admin = _factory.CreateAuthenticatedClient(seed.Admin, "Admin");

        var created = await CreateOfferAsync(admin, seed);
        var id = created.GetProperty("id").GetGuid();

        // Non-Admin override attempts return 403.
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await sales.PatchAsJsonAsync($"/api/offers/{id}/status", new { status = "Issued", @override = true })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await reviewer.PostAsJsonAsync($"/api/offers/{id}/review", new { decision = "Approve", contentRevision = 1, @override = true })).StatusCode);

        // 1. Issue without approval as Admin.
        var issueResp = await admin.PatchAsJsonAsync(
            $"/api/offers/{id}/status",
            new { status = "Issued", @override = true, overrideReason = "Customer deadline" });
        Assert.Equal(HttpStatusCode.OK, issueResp.StatusCode);
        var issuedOffer = await ReadJsonAsync(issueResp);
        Assert.Equal("Issued", issuedOffer.GetProperty("status").GetString());
        Assert.True(issuedOffer.GetProperty("issuedWithoutApproval").GetBoolean());

        // 2. Edit a non-draft offer as Admin.
        var editPayload = BuildOfferPayload(seed, rate: 175m);
        editPayload["override"] = true;
        editPayload["overrideReason"] = "Fix typo after issue";
        var editResp = await admin.PutAsJsonAsync($"/api/offers/{id}", editPayload);
        Assert.Equal(HttpStatusCode.OK, editResp.StatusCode);
        Assert.Equal("Issued", (await ReadJsonAsync(editResp)).GetProperty("status").GetString());

        // 3. Self-approve as Admin (requires override=true; without it returns 409).
        var selfNoOverride = await admin.PostAsJsonAsync(
            $"/api/offers/{id}/review",
            new { decision = "Approve", contentRevision = 2 });
        Assert.Equal(HttpStatusCode.Conflict, selfNoOverride.StatusCode);

        var selfApprove = await admin.PostAsJsonAsync(
            $"/api/offers/{id}/review",
            new { decision = "Approve", contentRevision = 2, @override = true, overrideReason = "Admin sign-off" });
        Assert.Equal(HttpStatusCode.OK, selfApprove.StatusCode);
        Assert.Equal("Approved", (await ReadJsonAsync(selfApprove)).GetProperty("reviewStatus").GetString());

        // 4. Revoke after issue as Admin.
        var revokeIssued = await admin.PostAsJsonAsync(
            $"/api/offers/{id}/review",
            new { decision = "Revoke", note = "Re-check terms", contentRevision = 2, @override = true, overrideReason = "Urgent fix" });
        Assert.Equal(HttpStatusCode.OK, revokeIssued.StatusCode);

        // 5. Reverse status order Issued -> Draft as Admin.
        var backToDraft = await admin.PatchAsJsonAsync(
            $"/api/offers/{id}/status",
            new { status = "Draft", @override = true, overrideReason = "Reopen" });
        Assert.Equal(HttpStatusCode.OK, backToDraft.StatusCode);
        Assert.Equal("Draft", (await ReadJsonAsync(backToDraft)).GetProperty("status").GetString());

        // 6. Issue incomplete offer (empty lines) as Admin.
        var emptyResp = await admin.PostAsJsonAsync("/api/offers", new
        {
            offerType = "Loc",
            customerId = seed.CustomerId,
            issueDate = "2026-11-10",
            paymentTermId = seed.PaymentTermId,
            currency = "EGP",
            documentLanguage = "En",
            lines = Array.Empty<object>()
        });
        Assert.Equal(HttpStatusCode.Created, emptyResp.StatusCode);
        var emptyId = (await ReadJsonAsync(emptyResp)).GetProperty("id").GetGuid();
        var issueEmpty = await admin.PatchAsJsonAsync(
            $"/api/offers/{emptyId}/status",
            new { status = "Issued", @override = true, overrideReason = "Blanket approval" });
        Assert.Equal(HttpStatusCode.OK, issueEmpty.StatusCode);

        // Wait briefly for queued audit writer to flush and assert override audit entries exist.
        await AssertOverrideAuditExistsAsync(id);
    }

    [Fact]
    public async Task Create_and_superseded_unapproved_issue_compute_caller_permissions_accurately()
    {
        var seed = await SeedHttpAsync();
        using var admin = _factory.CreateAuthenticatedClient(seed.Admin, "Admin");
        using var sales = _factory.CreateAuthenticatedClient(seed.SalesA, "Sales");
        using var reviewer = _factory.CreateAuthenticatedClient(seed.Reviewer, "Reviewer");

        var adminCreated = await CreateOfferAsync(admin, seed);
        Assert.True(adminCreated.GetProperty("canPrint").GetBoolean());

        var salesCreated = await CreateOfferAsync(sales, seed);
        var v1Id = salesCreated.GetProperty("id").GetGuid();
        Assert.False(salesCreated.GetProperty("canPrint").GetBoolean());

        // Issue v1 without approval as Admin, then create a newer v2 draft so v1 is no longer latest.
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync(
            $"/api/offers/{v1Id}/status",
            new { status = "Issued", @override = true, overrideReason = "Urgent issue" })).StatusCode);

        var reviseResp = await sales.PostAsync($"/api/offers/{v1Id}/revise", null);
        Assert.Equal(HttpStatusCode.Created, reviseResp.StatusCode);

        var v1ForReviewer = await ReadJsonAsync(await reviewer.GetAsync($"/api/offers/{v1Id}"));
        Assert.True(v1ForReviewer.GetProperty("issuedWithoutApproval").GetBoolean());
        Assert.True(v1ForReviewer.GetProperty("canReview").GetBoolean());
    }

    private async Task AssertOverrideAuditExistsAsync(Guid offerId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!timeout.IsCancellationRequested)
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var count = await db.AuditLogs.CountAsync(
                row => row.EntityId == offerId && row.Action == "offer.admin_override");
            if (count >= 4)
            {
                return;
            }

            await Task.Delay(30);
        }

        Assert.Fail($"Expected offer.admin_override audit entries for {offerId}.");
    }

    private static Dictionary<string, object?> BuildOfferPayload(HttpSeed seed, decimal rate = 100m) => new()
    {
        ["offerType"] = "Loc",
        ["customerId"] = seed.CustomerId,
        ["issueDate"] = "2026-11-10",
        ["paymentTermId"] = seed.PaymentTermId,
        ["currency"] = "EGP",
        ["documentLanguage"] = "En",
        ["lines"] = new[]
        {
            new
            {
                id = Guid.NewGuid(),
                sortOrder = 1,
                materialId = seed.MaterialId,
                ratePerKg = rate,
                packaging = new[]
                {
                    new { id = Guid.NewGuid(), sortOrder = 1, packageTypeId = seed.DrumId, weightPerPackageKg = 200m, packages = 2 }
                }
            }
        }
    };

    private static (User Admin, User Sales, User Reviewer, User Accountant, Customer Customer, PaymentTerm PaymentTerm, Material Material, PackageType Drum) SeedReviewUsers(TestDatabase db)
    {
        var admin = new User { Username = "adm", FullName = "Admin User", Initials = "AD", PasswordHash = "x", Role = UserRole.Admin };
        var sales = new User { Username = "sls", FullName = "Sales User", Initials = "SL", PasswordHash = "x", Role = UserRole.Sales };
        var reviewer = new User { Username = "rev", FullName = "Reviewer User", Initials = "RV", PasswordHash = "x", Role = UserRole.Reviewer };
        var accountant = new User { Username = "acc", FullName = "Accountant User", Initials = "AC", PasswordHash = "x", Role = UserRole.Accountant };
        var customer = new Customer { CustomerCode = "C1", Name = "Acme", Address = "Addr", City = "Cairo" };
        var term = new PaymentTerm { Code = "cash", Label = "Cash", LabelAr = "نقدا", Days = 0 };
        var material = new Material { ItemCode = "M1", Name = "Polyol", Category = "Polyol" };
        var drum = new PackageType { Name = "Drum", NameAr = "برميل" };
        db.Context.AddRange(admin, sales, reviewer, accountant, customer, term, material, drum);
        db.Context.SaveChanges();
        return (admin, sales, reviewer, accountant, customer, term, material, drum);
    }

    private static OfferDraftDto BuildDraft(
        (User Admin, User Sales, User Reviewer, User Accountant, Customer Customer, PaymentTerm PaymentTerm, Material Material, PackageType Drum) setup,
        decimal rate = 100m) => new()
    {
        OfferType = OfferType.Loc,
        IssueDate = new DateOnly(2026, 11, 10),
        CustomerId = setup.Customer.Id,
        PaymentTermId = setup.PaymentTerm.Id,
        Currency = "EGP",
        Lines =
        [
            new OfferDraftLineDto
            {
                Id = Guid.NewGuid(),
                SortOrder = 1,
                MaterialId = setup.Material.Id,
                RatePerKg = rate,
                Packaging =
                [
                    new OfferDraftPackagingDto
                    {
                        Id = Guid.NewGuid(),
                        SortOrder = 1,
                        PackageTypeId = setup.Drum.Id,
                        WeightPerPackageKg = 200m,
                        Packages = 2
                    }
                ]
            }
        ]
    };

    private async Task<HttpSeed> SeedHttpAsync()
    {
        var salesA = _factory.SeedUser(UserRole.Sales);
        var salesB = _factory.SeedUser(UserRole.Sales);
        var reviewer = _factory.SeedUser(UserRole.Reviewer);
        var accountant = _factory.SeedUser(UserRole.Accountant);
        var admin = _factory.SeedUser(UserRole.Admin);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return new HttpSeed(
            salesA,
            salesB,
            reviewer,
            accountant,
            admin,
            (await db.Customers.AsNoTracking().FirstAsync(c => c.CustomerCode == "CUST-DURAVIT")).Id,
            (await db.PaymentTerms.AsNoTracking().FirstAsync(t => t.Code == "cheque-30")).Id,
            (await db.Materials.AsNoTracking().FirstAsync(m => m.ItemCode == "50001")).Id,
            (await db.PackageTypes.AsNoTracking().FirstAsync(p => p.Name == "Drum")).Id);
    }

    private static async Task<JsonElement> CreateOfferAsync(HttpClient client, HttpSeed seed)
    {
        var lineId = Guid.NewGuid();
        var pkgId = Guid.NewGuid();
        var response = await client.PostAsJsonAsync("/api/offers", new
        {
            offerType = "Loc",
            customerId = seed.CustomerId,
            issueDate = "2026-11-10",
            paymentTermId = seed.PaymentTermId,
            currency = "EGP",
            documentLanguage = "En",
            lines = new[]
            {
                new
                {
                    id = lineId,
                    sortOrder = 1,
                    materialId = seed.MaterialId,
                    ratePerKg = 100m,
                    packaging = new[]
                    {
                        new { id = pkgId, sortOrder = 1, packageTypeId = seed.DrumId, weightPerPackageKg = 200m, packages = 2 }
                    }
                }
            }
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadJsonAsync(response);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    private sealed record HttpSeed(
        Guid SalesA,
        Guid SalesB,
        Guid Reviewer,
        Guid Accountant,
        Guid Admin,
        Guid CustomerId,
        Guid PaymentTermId,
        Guid MaterialId,
        Guid DrumId);
}
